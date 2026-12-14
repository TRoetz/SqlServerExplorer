# sqldoc — SQL Server → Markdown + Full-Environment SQLite + EA Knowledge Graph

Documents SQL Server as **Markdown**, persists the **entire environment** into a
**SQLite** store, and projects everything into a single **knowledge graph**
(`graph_node` + `graph_edge`) so that

```
Capability → Application → Database → Table → Report / SSIS / Job / Procedure
```

are all nodes and edges — making **impact analysis a graph traversal**.

## Pipeline

```
sqldoc  --sqlite estate.db          persist environment + lineage
        --import-ea ea.json         add the manual EA layer (capabilities/apps)
        (auto) BuildGraph()         project relational + EA → graph_node/edge
        --graph / --export-json     estate graph / dashboard dataset
WebApp/                             reads the store; D3 dashboard + Impact page
```

## The knowledge graph (this release)

**Manual EA layer** (`--import-ea ea.json`, see `ea-example.json`):
`capability`, `application`, `capability_application`, `application_database`.

**Unified graph** built by `GraphBuilder`:
| Edge | Meaning |
|---|---|
| Capability **REALIZES** Application | business realises app |
| Application **DEPLOYS** Database | app owns db |
| Database **CONTAINS** Table/View/Proc/Func | structure |
| Report/SSIS **USES/WRITES** Table | from RDL / connection / object_ref |
| AgentJob **EXECUTES** SsisPackage | from dtexec step |
| Table **REFERENCES** Table | foreign key |

**Impact analysis** = walk INCOMING edges of a node transitively (recursive CTE
over `graph_edge`). Clicking `dbo.Customer` returns the Reports, SSIS packages,
Jobs, referencing Tables — and rolls up to the **Application** and **Business
Capability** impacted.

## Usage

```bash
# Document + persist + import EA + build graph in one pass
sqldoc --server sql-rs03.contoso.com --trust-cert --sqlite estate.db --output dict.md --import-ea ea.json

# Or import EA / rebuild the graph later (no server needed)
sqldoc --sqlite estate.db --import-ea ea.json      # import + rebuild
sqldoc --sqlite estate.db --build-graph            # rebuild only

# Run the WebApp
cd WebApp && SQLDOC_DB=../estate.db dotnet run      # http://localhost:5000
```

## WebApp pages

Overview • **Impact Analysis** • Databases (drill-down) • ER Diagram •
**Applications** • **Capabilities** • Timelines • Search.

The **Impact Analysis** page shows, for any table:
- a **Business impact** banner (Capabilities + Applications),
- grouped **Used by** panels (Reports / SSIS / Jobs / Procedures / Tables),
- a **D3 subgraph** with the focus node in red and all upstream dependents.

Click a table in **ER Diagram** or **Databases**, or pick one from **Search**,
to run impact instantly. See `WebApp/README.md` and `capability-model.md`.

## Endpoints (new)

| Route | Returns |
|---|---|
| `/api/impact/{nodeKey}` | direct consumers, grouped roll-up, business impact, subgraph |
| `/api/knowledge-graph` | full node/edge graph |
| `/api/applications`, `/api/capabilities` | EA layer |
| `/api/node/table/{db}/{schema}/{name}` | resolve a table to its node key |

## Store

29 tables + 14 views. The graph lives in `graph_node`/`graph_edge`; the EA layer
in `capability`/`application`/mappings; JSON views (`v_json_knowledge_graph`,
`v_json_applications`, `v_json_capabilities`, …) feed the WebApp directly.

> Note: stored-procedure **bodies** are not parsed yet, so a proc's internal
> table usage isn't auto-mapped (Reports, SSIS and Agent-TSQL steps are). Procs
> still appear as CONTAINED objects and FK REFERENCES targets. Parsing
> `OBJECT_DEFINITION` is the next lineage enhancement.

## Proc-body parsing (this release)

Stored-procedure and function **bodies** are now captured (`OBJECT_DEFINITION`)
and parsed for lineage: `FROM`/`JOIN` → **USES** (Read), `INSERT`/`UPDATE`/
`DELETE`/`MERGE` targets → **WRITES**, `EXEC` → **EXECUTES**. Because a routine's
consumer node key *is* its object node key, the same node is both **CONTAINED**
by its database and a **consumer** of the tables it touches — so procs now appear
in a table's impact set (e.g. `usp_LoadCustomer WRITES dbo.Customer`).

> Requires `VIEW DEFINITION` on the routines (covered by `db_datareader` or a
> `VIEW DEFINITION` grant). Dynamic SQL built at runtime still won't be captured.

## Cross-cutting concern overlays (this release)

Concerns (Security, Information Governance, …) are modelled as **first-class
nodes** on the same graph, linked to their targets with **APPLIES_TO** edges:

- Import via the `concerns` section of your EA JSON (see `ea-example.json`):
  each concern has a `name`, `category`, optional `description`, and `appliesTo`
  targets of type `Capability` / `Application` / `Database` / `Table` / `View` /
  `Procedure` / `Function`.
- A **Concerns** page lists them by category with their assignments.
- The **Impact** page shows a *"Cross-cutting concerns in scope"* banner —
  concerns attached to the focus **or** to anything reachable up through
  Application → Capability. So changing a `Confidential` table surfaces both the
  table's governance tag **and** the Security controls on its owning capability.

```bash
sqldoc --sqlite estate.db --import-ea ea.json     # imports EA + concerns, rebuilds graph
```

### What happens when you scan a second server

If you run:

```
sqldoc --server sql-prd01.contoso.com --trust-cert --output prd01.md --sqlite estate.db
```

against the same estate.db, the tool adds sql-prd01.contoso.com's data alongside sql-qa01.contoso.com's. Both servers coexist in the one store, building your estate-wide picture.

###  Why it's safe — the design
Each server is a distinct row. The server table is keyed by name, so sql-qa01.contoso.com and sql-prd01.contoso.com are separate nodes.
Server-qualified everything. Databases are unique per (server, name), and objects/procs/consumers all hang off their server. So even if both servers have a database called Orders, they're kept completely separate — no collision, no overwrite.
Idempotent, additive writes. Every insert uses natural keys with ON CONFLICT, plus first_seen/last_seen timestamps. Nothing gets deleted; new data is inserted, existing data is refreshed.
The one nuance worth knowing
Action	Effect on estate.dbScan a new server (qa01 → then prd01)	✅ Adds prd01; qa01 untouched
Re-scan the same server (qa01 again)	🔄 Refreshes qa01's rows only; other servers untouched
--import-ea / graph rebuild	🔁 Rebuilds graph_node/graph_edge from all servers' data (this is correct — the graph always reflects the full store)

So re-running qa01 later just updates qa01 to its latest state; it never disturbs prd01.

If you'd rather keep them separate

Point --sqlite at a different file:

sqldoc --server sql-prd01.contoso.com --trust-cert --output prd01.md --sqlite prd01-only.db


That creates an independent store. But for the cross-server graph, cross-database join detection, and a single WebApp view of the whole estate, keeping them in one estate.db is the intended (and more powerful) approach — the graph then shows interconnections between servers, including cross-server links highlighted in red.

### After adding a second server

You'll want to rebuild the graph so it incorporates the new server (and re-apply EA if you added mappings for it):

```
sqldoc --sqlite estate.db --import-ea ea.json    # re-imports EA + rebuilds graph across ALL servers
```

Then the WebApp's Overview and Impact pages automatically reflect both servers — no redeploy needed.

Bottom line: scanning the next server is purely additive. Your qa01 data — and any EA mappings you've curated — stay intact.