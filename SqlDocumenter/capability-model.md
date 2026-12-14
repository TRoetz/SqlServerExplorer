# Connecting Your Capability Model

The capability mind-maps you maintain (your top-level domains) are the
**missing top layer**. Import them so impact analysis reaches Business Capability.

## 1. Author `ea.json`

```json
{
  "capabilities": [
    { "name": "Customer Experience", "domain": "Core" },
    { "name": "Infrastructure Operations", "domain": "Core" }
  ],
  "applications": [
    { "name": "AppOne", "businessOwner": "Alice", "technicalOwner": "Bob",
      "lifecycle": "Production", "capabilities": ["Customer Experience"], "databases": ["AppOneDB"] },
    { "name": "AssetApp", "capabilities": ["Infrastructure Operations"], "databases": ["AssetAppDB"] }
  ]
}
```

Each application lists the **capabilities** it realises and the **databases** it
deploys (matched by name to discovered databases).

## 2. Import + build the graph

```bash
sqldoc --sqlite estate.db --import-ea ea.json
```

This upserts `capability`, `application`, `capability_application`,
`application_database`, then rebuilds `graph_node`/`graph_edge` so the chain
Capability → Application → Database → Table is live.

## 3. Result

When `dbo.Customer` changes, the Impact page shows:

- **Business Capability Impacted:** ✓ Customer Experience
- **Applications Impacted:** ✓ AppOne
- **Reports / Jobs / Packages Impacted:** the technical consumers

This is true **business impact analysis**, aligned to your capability model and
ready to overlay cross-cutting concerns (Security, Information Governance, etc.)
as additional node/edge types in the same graph.
