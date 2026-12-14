# SQL Server Explorer

A two-part toolset that documents a SQL Server estate and turns it into an
analyzable knowledge graph:

| Component | What it is | Output |
|---|---|---|
| **`SqlDocumenter/`** (`sqldoc`) | .NET 8 CLI that scans one or more SQL Server instances (databases, SSRS, SSIS, Agent) and persists everything into a SQLite store | Markdown data dictionary, `estate.db`, graph exports, dashboard JSON |
| **`WebApp/`** (`EstateDashboard`) | ASP.NET Core app + single-page D3 dashboard that reads the SQLite store | Interactive web UI: impact analysis, ER diagrams, timelines, search |

The core idea: every object in the estate — databases, tables, views, procs,
functions, reports, SSIS packages, agent jobs — becomes a **node**, and every
relationship (contains, uses, writes, executes, references) becomes an
**edge**. Impact analysis is then just a graph traversal.

## What it produces

1. **Markdown data dictionary** (`--output`, default `sql-dictionary.md`) —
   server properties, per-database object counts, tables/columns/indexes/FKs,
   routine definitions, SSRS/SSIS/Agent inventory.
2. **SQLite estate store** (`--sqlite estate.db`) — 29 tables + views holding
   the full environment snapshot plus a unified knowledge graph
   (`graph_node` / `graph_edge`). Additive and idempotent: scanning more
   servers into the same file builds an estate-wide picture; re-scanning a
   server refreshes only its own rows.
3. **Graph exports** (`--graph`, formats mermaid/dot/graphml) — the estate
   graph as a standalone file for Gephi, Graphviz, etc.
4. **Dashboard JSON** (`--export-json`) — pre-built dataset for the dashboard.
5. **Web dashboard** (EstateDashboard) — Overview, Impact Analysis, Assessment,
   Infrastructure, Databases drill-down, ER Diagram, Applications,
   Capabilities, Concerns, Timelines, Search.

## Quick start

Requires the **.NET 8 SDK** and a SQL Server account with at least
`db_datareader` (+ `VIEW DEFINITION` for routine bodies).

```bash
# Build
dotnet build SqlDocumenter/SqlDocumenter.csproj -c Release
dotnet build WebApp/EstateDashboard.csproj -c Release

# Scan a server: dictionary + store in one pass (Windows auth by default)
./SqlDocumenter/bin/Release/net8.0/sqldoc.exe \
    --server sql-qa01.contoso.com --trust-cert \
    --output qa01-dictionary.md --sqlite estate.db

# Add the manual EA layer (capabilities/applications/concerns) and rebuild graph
./SqlDocumenter/bin/Release/net8.0/sqldoc.exe --sqlite estate.db --import-ea ea.json

# Serve the dashboard
SQLDOC_DB=estate.db dotnet run --project WebApp -c Release   # http://localhost:5000
```

The EA file schema (capabilities, applications, concerns, infrastructure,
package assessments) is documented by the worked example in
[`SqlDocumenter/ea-example.json`](SqlDocumenter/ea-example.json).

## CLI reference (`sqldoc`)

| Flag | Meaning |
|---|---|
| `--server` / `--connection` | Target instance or full connection string (required unless in store-only mode) |
| `--user` / `--password` | SQL auth; omit for Integrated Security |
| `--trust-cert` | Trust self-signed server certificate (connections are encrypted by default) |
| `--databases a,b,c` | Limit scan to specific databases |
| `--output <file>` | Markdown dictionary path (default `sql-dictionary.md`) |
| `--sqlite <store.db>` | SQLite estate store |
| `--import-ea <ea.json>` | Import capabilities/applications/concerns, then rebuild graph |
| `--build-graph` | Rebuild `graph_node`/`graph_edge` only (no server needed) |
| `--graph <file>` / `--graph-format mermaid\|dot\|graphml` | Export estate graph |
| `--export-json <file>` | Export dashboard dataset |
| `--include-system` | Include system databases |
| `--no-ssrs` / `--no-agent` / `--no-ssis` | Skip those subsystems |

Store-only modes (`--import-ea`, `--build-graph`, `--graph`, `--export-json`)
never connect to a server.

## Knowledge graph model

Manual EA layer (from `ea.json`): **Capability → Application → Database**.
Scanned layer: **Database → Table/View/Proc/Func**, plus consumers derived from
SSRS RDL datasets, SSIS connections/components, and Agent job steps.

| Edge | Source of truth |
|---|---|
| Capability REALIZES Application | EA JSON |
| Application DEPLOYS Database | EA JSON |
| Database CONTAINS object | scan |
| Report/SSIS/Proc USES or WRITES Table | RDL parse, `OBJECT_DEFINITION` lineage parsing (`FROM`/`JOIN` → read; `INSERT`/`UPDATE`/`DELETE`/`MERGE` → write; `EXEC` → execute) |
| AgentJob EXECUTES SsisPackage | dtexec step parse |
| Table REFERENCES Table | foreign keys |
| Concern APPLIES_TO node | EA JSON (`concerns` section) |

Impact analysis walks incoming edges transitively (recursive CTE over
`graph_edge`): clicking a table returns its reports, packages, jobs and
referencing tables, rolled up to the owning Application and Business Capability.

## WebApp API

`/api/dashboard`, `/api/databases`, `/api/database/{id}/objects`,
`/api/object/{id}`, `/api/database/{id}/er`, `/api/timeline/ssis`,
`/api/timeline/agent`, `/api/applications`, `/api/capabilities`,
`/api/concerns`, `/api/infrastructure`, `/api/knowledge-graph`,
`/api/assessment`, `/api/taskfactory`, `/api/impact/{nodeKey}`,
`/api/impact/site/{nodeKey}`, `/api/search`, `/healthz`.

The store path is resolved from `SQLDOC_DB` env var, first CLI arg,
`StorePath` in `appsettings.json`, or `estate.db` by default.

## Known limits

- Dynamic SQL built at runtime is not captured.
- Routine-body lineage needs `VIEW DEFINITION`; SSRS/SSIS/Agent inventory needs
  access to their catalog views (`ReportServer`, `SSISDB`, `msdb`).

Further detail: [`SqlDocumenter/README.md`](SqlDocumenter/README.md),
[`SqlDocumenter/SQLDoc-Capabilities.md`](SqlDocumenter/SQLDoc-Capabilities.md),
[`SqlDocumenter/capability-model.md`](SqlDocumenter/capability-model.md).