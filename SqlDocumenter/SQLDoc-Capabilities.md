# SQLDoc — Complete Capability Overview

> An enterprise architecture discovery and impact-analysis platform for SQL Server.
> It reads a live SQL Server environment, persists everything into an accumulating
> **knowledge graph** (SQLite), enriches it with your **capability model** and
> **cross-cutting concerns**, and exposes it through an interactive **D3.js web app**.

---

## Table of Contents

1. [What It Is](#what-it-is)
2. [The `sqldoc` CLI Tool](#part-1-the-sqldoc-cli-tool)
   - [Discovery](#-discovery--what-it-reads-from-sql-server)
   - [Lineage Extraction](#-lineage-extraction--the-clever-part)
   - [Persistence & Knowledge Graph](#-persistence--the-sqlite-knowledge-store)
   - [Enterprise Architecture Layer](#-enterprise-architecture-layer)
   - [Outputs](#-outputs)
3. [The WebApp](#part-2-the-webapp--what-you-can-view)
4. [The Big Picture](#the-big-picture)
5. [Quick Start](#quick-start)

---

## What It Is

Over its build, SQLDoc evolved from a simple schema documenter into a **full enterprise
architecture discovery and impact-analysis platform**. It:

- Reads a live SQL Server environment **read-only** (structure + automation + code).
- Extracts **lineage** — who reads/writes/executes every table, view and procedure.
- Persists it into a **31-table SQLite knowledge store** built around a single
  unified **graph (`graph_node` + `graph_edge`)**.
- Lets you overlay your **business capability model**, **applications**, and
  **cross-cutting concerns** (Security, Information Governance, …).
- Serves an interactive **D3.js dashboard** whose headline feature is
  **business impact analysis** — click a table, see everything (technical *and*
  business) that depends on it.

---

## Part 1: The `sqldoc` CLI Tool

The tool connects to a SQL Server instance (Windows or SQL authentication) and performs
**read-only** metadata discovery across the entire environment.

### 🔍 Discovery — what it reads from SQL Server

#### Structural layer

| Object | Captured detail |
|---|---|
| **Server** | Name, edition, version, patch level, collation |
| **Databases** | Owner, size, collation, recovery model, compatibility level, online state |
| **Tables & Views** | Row counts, data size, `MS_Description` comments |
| **Columns** | Ordinal, rendered data type (`nvarchar(200)`, `decimal(18,2)`), nullability, primary key, identity, computed, default constraints, descriptions |
| **Indexes** | Type (clustered/nonclustered), unique/PK flags, key columns, included columns |
| **Foreign keys** | Columns, referenced table/columns, cascade actions |
| **Procedures & Functions** | Parameters (with direction) **and the full T-SQL body** via `OBJECT_DEFINITION` |

#### Automation layer

- **SSRS (Reporting Services)** — auto-detects a ReportServer catalog and extracts
  reports, shared datasets, data sources, subscriptions, and execution stats. It
  **cracks open each report's RDL** (BOM-sniffed, namespace-agnostic XML) to recover
  the actual SQL, dataset commands, and returned fields.
- **SSIS (Integration Services)** — discovers packages from **both** storage models
  (SSISDB catalog *and* legacy MSDB), parses `.dtsx` connection managers for target
  server/database (**passwords stripped**), and pulls execution history.
- **SQL Agent** — jobs, steps (with subsystem), schedules (decoded to human-readable
  frequency), and run history. Parses `dtexec` command lines to link jobs → packages,
  and TSQL steps → databases.

### 🧠 Lineage Extraction — the clever part

For every SQL source it finds (report datasets, proc/function bodies, Agent TSQL steps),
it parses the T-SQL to classify object references:

| Pattern | Access type |
|---|---|
| `FROM` / `JOIN` | **Read** (USES) |
| `INSERT` / `UPDATE` / `DELETE` / `MERGE` | **Write** (WRITES) |
| `EXEC` | **Execute** |

It strips comments, string literals, and CTE aliases to avoid false positives, and
resolves two-part names (`dbo.Customer`) back to their owning database.

> **Example** — parsing `usp_LoadCustomer` correctly yields:
> `WRITES dbo.Customer`, `WRITES dbo.AuditLog`, `USES dbo.Property`, `USES stg.CustomerStage`.

### 💾 Persistence — the SQLite knowledge store

Everything lands in a **31-table SQLite database** that becomes a queryable, accumulating
model of your entire estate:

- **Idempotent** — re-running refreshes rather than duplicates (natural keys +
  `first_seen` / `last_seen`).
- **Multi-server** — point every server at the *same* file to build an
  organisation-wide picture.
- **The unified knowledge graph** — `graph_node` + `graph_edge` tables where
  **everything becomes nodes and edges**:

```
Capability → Application → Database → Table → Report / SSIS / Job / Procedure
```

Edge types: `REALIZES`, `DEPLOYS`, `CONTAINS`, `USES`, `WRITES`, `EXECUTES`,
`REFERENCES`, `CONNECTS`, `APPLIES_TO`.

### 🏛️ Enterprise Architecture Layer

You curate the top layer via a simple JSON import (`--import-ea ea.json`):

- **Capabilities** — your capability model (your top-level domains).
- **Applications** — with business owner, technical owner, lifecycle, investment class.
- **Mappings** — Capability → Application → Database.
- **Cross-cutting concerns** — Security, Information Governance, etc., attached to any
  node (Capability, Application, Database, Table, View, Procedure, Function) via
  `APPLIES_TO` edges.

### 📤 Outputs

| Command | Produces |
|---|---|
| `--output dict.md` | Human-readable **Markdown data dictionary** |
| `--sqlite estate.db` | The full **SQLite knowledge store** |
| `--graph estate.mmd` | Whole-estate graph as **Mermaid / DOT / GraphML** (Gephi / yEd / Graphviz) |
| `--export-json` | Dashboard dataset for the WebApp |
| `--import-ea ea.json` | Imports EA + concerns, rebuilds the graph |

---

## Part 2: The WebApp — what you can view

A separate .NET web app reads the SQLite store (**no SQL Server access needed**) and
serves an interactive **D3.js dashboard**.

### 🗺️ Overview
Summary cards (servers, databases, objects, reports, packages, jobs, applications,
capabilities, graph nodes/edges) plus an interactive **force-directed estate graph** —
databases as nodes (sized by object count), interconnections as weighted edges,
**cross-server links highlighted in red**.

### 💥 Impact Analysis — *the killer feature*
Click any table (from Search, ER diagram, or Databases) and instantly see:

- **Business impact banner** — ✓ which **Capabilities** and **Applications** are affected.
- **Cross-cutting concerns in scope** — Security / Governance overlays on the table
  *and* on its owning capability.
- **"Used by" panels** — grouped counts of Reports, SSIS packages, Jobs, Procedures,
  and referencing Tables.
- **A D3 subgraph** with the focus node in **red** and all upstream dependents highlighted.

> *"If I change `dbo.Customer`, it impacts the **Customer Experience** capability,
> the **AppOne** application, 2 reports, the **CRM Sync** package, and the
> **Nightly ETL** job — and it carries **Confidential (Information Governance)** and
> **MFA Required (Security)** concerns."*

### 🗄️ Databases
A database selector → object list → click any object for a full **drill-down**: columns,
indexes, foreign keys, and parameters. Each object has an **"Impact →"** button.

### 🔗 ER Diagram
Per-database **foreign-key entity-relationship graph** — directed edges from referencing
to referenced tables, `CASCADE` deletes shown as dashed red, node size proportional to
column count. **Click any table to run Impact Analysis.**

### 🏢 Applications & 🎯 Capabilities
Browse the EA layer — applications with their owners, lifecycle, mapped capabilities and
databases; capabilities with their realizing applications.

### ⚠️ Concerns
Cross-cutting concern overlays grouped by category (Security, Information Governance),
showing every assignment — which tables, applications, databases, or capabilities each
concern applies to.

### 📊 Timelines
**SSIS package executions** and **SQL Agent job runs** as lane charts — bar height
proportional to duration, colour-coded by status (green = success, red = failed).

### 🔎 Search
A type-ahead that spans **everything** — tables, columns, reports, packages, jobs,
applications, capabilities. Clicking a result jumps straight to its Impact Analysis.

---

## The Big Picture

What makes this powerful is that it's all **one graph**. Because discovery data, EA
mappings, and concern overlays all become nodes and edges in the same model,
**impact analysis is just a graph traversal** — a recursive walk up the dependency chain
from any table to the business capabilities it supports.

```mermaid
graph TD
    A[Capability Model] --> B[Application]
    B --> C[Database]
    C --> D[Table]
    D --> E[Stored Procedure]
    D --> F[View]
    D --> G[SSIS Package]
    D --> H[SQL Agent Job]
    D --> I[SSRS Report]
    G --> D
    H --> G
    I --> D
    B --> J[Business Owner]
    B --> K[Technical Owner]
    L[Cross-Cutting Concern] -.APPLIES_TO.-> A
    L -.APPLIES_TO.-> D
    D --> M[Impact Analysis Engine]
```

You've effectively built an **EA knowledge graph directly aligned to your capability
model** — populated automatically from live SQL Server discovery and enriched with manual
business context. This is the missing top layer that connects **technical lineage** to
**business value**.

---

## Quick Start

```bash
# 1. Discover a server, write the dictionary, persist to SQLite, import EA + concerns
sqldoc --server sql-rs03.contoso.com --trust-cert \
       --output dict.md \
       --sqlite estate.db \
       --import-ea ea.json

# 2. Accumulate more servers into the SAME store (idempotent)
sqldoc --server sql-prd01.contoso.com --trust-cert --sqlite estate.db --output prd01.md

# 3. Export a whole-estate graph (no server needed)
sqldoc --sqlite estate.db --graph estate.mmd --graph-format mermaid   # or dot | graphml

# 4. Run the WebApp against the store
cd WebApp && SQLDOC_DB=../estate.db dotnet run    # → http://localhost:5000
```

### At a glance

| Layer | Source | Result |
|---|---|---|
| **Structure** | `sys.*` / `INFORMATION_SCHEMA` | Databases, tables, columns, keys, indexes |
| **Code** | `OBJECT_DEFINITION`, RDL, `.dtsx`, Agent steps | Proc/report/package/job lineage |
| **Graph** | Projected from all of the above | `graph_node` + `graph_edge` |
| **Business** | `--import-ea ea.json` | Capabilities, applications, concerns |
| **View** | WebApp (D3.js) | Impact analysis, ER, timelines, search |

---

*Generated by SQLDoc — turning SQL Server discovery into a business-aligned EA knowledge graph.*
