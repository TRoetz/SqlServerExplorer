namespace SqlDocumenter;

/// <summary>Fallback copy of schema.sql embedded in the binary (generated).</summary>
internal static class EmbeddedSchema
{
    public const string Ddl = @"-- =====================================================================
-- sqldoc — environment + lineage + EA knowledge graph (SQLite schema)
-- Layers: 1 Structural, 2 Automation, 3 Lineage, 4 EA, 4b Concerns,
--         5 Knowledge graph, 6 Physical infrastructure, 7 Arch attributes,
--         8 Runtime component assessment (Task Factory / 3rd-party)  [v3]
-- =====================================================================
PRAGMA foreign_keys = ON;
CREATE TABLE IF NOT EXISTS snapshot (
    snapshot_id INTEGER PRIMARY KEY, taken_at TEXT NOT NULL, server_name TEXT NOT NULL, tool_version TEXT);
-- 1. Structural
CREATE TABLE IF NOT EXISTS server (
    server_id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE, edition TEXT,
    product_version TEXT, product_level TEXT, collation TEXT,
    host_name TEXT, ip_address TEXT, first_seen TEXT, last_seen TEXT);
CREATE TABLE IF NOT EXISTS database (
    database_id INTEGER PRIMARY KEY, server_id INTEGER NOT NULL REFERENCES server(server_id),
    name TEXT NOT NULL, owner TEXT, create_date TEXT, collation TEXT, recovery_model TEXT,
    compatibility_level TEXT, size_mb REAL, is_ssrs_catalog INTEGER DEFAULT 0, access_error TEXT,
    first_seen TEXT, last_seen TEXT, UNIQUE (server_id, name));
CREATE TABLE IF NOT EXISTS db_object (
    object_id INTEGER PRIMARY KEY, database_id INTEGER NOT NULL REFERENCES database(database_id),
    schema_name TEXT NOT NULL, object_name TEXT NOT NULL, object_type TEXT, row_count INTEGER,
    size_mb REAL, description TEXT, modified TEXT, definition TEXT, first_seen TEXT, last_seen TEXT,
    UNIQUE (database_id, schema_name, object_name));
CREATE TABLE IF NOT EXISTS db_column (
    column_id INTEGER PRIMARY KEY, object_id INTEGER NOT NULL REFERENCES db_object(object_id),
    ordinal INTEGER, name TEXT NOT NULL, data_type TEXT, is_nullable INTEGER, is_identity INTEGER,
    is_computed INTEGER, is_primary_key INTEGER, default_definition TEXT, description TEXT,
    UNIQUE (object_id, name));
CREATE TABLE IF NOT EXISTS db_index (
    index_id INTEGER PRIMARY KEY, object_id INTEGER NOT NULL REFERENCES db_object(object_id),
    name TEXT, type TEXT, is_primary_key INTEGER, is_unique INTEGER, key_columns TEXT,
    included_columns TEXT, UNIQUE (object_id, name));
CREATE TABLE IF NOT EXISTS db_foreign_key (
    fk_id INTEGER PRIMARY KEY, object_id INTEGER NOT NULL REFERENCES db_object(object_id),
    name TEXT, columns TEXT, referenced_table TEXT, referenced_columns TEXT,
    delete_action TEXT, update_action TEXT, UNIQUE (object_id, name));
CREATE TABLE IF NOT EXISTS routine_parameter (
    param_id INTEGER PRIMARY KEY, object_id INTEGER NOT NULL REFERENCES db_object(object_id),
    ordinal INTEGER, name TEXT, data_type TEXT, is_output INTEGER, UNIQUE (object_id, name));
-- 3. Consumers + lineage
CREATE TABLE IF NOT EXISTS consumer (
    consumer_id INTEGER PRIMARY KEY, server_id INTEGER REFERENCES server(server_id),
    consumer_type TEXT NOT NULL, name TEXT NOT NULL, parent_name TEXT, first_seen TEXT, last_seen TEXT,
    UNIQUE (server_id, consumer_type, name));
CREATE TABLE IF NOT EXISTS query_context (
    context_id INTEGER PRIMARY KEY, consumer_id INTEGER NOT NULL REFERENCES consumer(consumer_id),
    context_name TEXT, command_type TEXT, command_text TEXT, command_hash TEXT,
    snapshot_id INTEGER REFERENCES snapshot(snapshot_id), UNIQUE (consumer_id, context_name, command_hash));
CREATE TABLE IF NOT EXISTS object_ref (
    ref_id INTEGER PRIMARY KEY, context_id INTEGER NOT NULL REFERENCES query_context(context_id),
    server_name TEXT, database_name TEXT, schema_name TEXT, object_name TEXT NOT NULL,
    full_ref TEXT NOT NULL, access_type TEXT DEFAULT 'Read', resolved INTEGER DEFAULT 0);
CREATE TABLE IF NOT EXISTS connection (
    connection_id INTEGER PRIMARY KEY, consumer_id INTEGER NOT NULL REFERENCES consumer(consumer_id),
    name TEXT, server TEXT, database_name TEXT, provider TEXT,
    snapshot_id INTEGER REFERENCES snapshot(snapshot_id), UNIQUE (consumer_id, name, server, database_name));
-- 2. SSRS / SSIS / Agent detail
CREATE TABLE IF NOT EXISTS ssrs_report (
    ssrs_report_id INTEGER PRIMARY KEY, database_id INTEGER REFERENCES database(database_id),
    path TEXT NOT NULL, name TEXT, item_type TEXT, hidden INTEGER, description TEXT,
    modified_by TEXT, modified_date TEXT, UNIQUE (database_id, path));
CREATE TABLE IF NOT EXISTS ssrs_dataset (
    ssrs_dataset_id INTEGER PRIMARY KEY, ssrs_report_id INTEGER NOT NULL REFERENCES ssrs_report(ssrs_report_id),
    name TEXT, data_source TEXT, command_type TEXT, command_text TEXT, fields TEXT, UNIQUE (ssrs_report_id, name));
CREATE TABLE IF NOT EXISTS ssrs_datasource (
    ssrs_datasource_id INTEGER PRIMARY KEY, database_id INTEGER REFERENCES database(database_id),
    path TEXT, name TEXT, provider TEXT, credential_retrieval TEXT, enabled INTEGER, UNIQUE (database_id, path));
CREATE TABLE IF NOT EXISTS ssrs_subscription (
    ssrs_subscription_id INTEGER PRIMARY KEY, database_id INTEGER REFERENCES database(database_id),
    report_path TEXT, owner TEXT, delivery TEXT, last_status TEXT, last_run_time TEXT,
    UNIQUE (database_id, report_path, owner, delivery));
CREATE TABLE IF NOT EXISTS ssis_package (
    ssis_package_id INTEGER PRIMARY KEY, server_id INTEGER REFERENCES server(server_id),
    storage TEXT, folder TEXT, project TEXT, name TEXT, qualified_name TEXT, owner TEXT,
    description TEXT, last_deployed TEXT,
    uses_task_factory INTEGER DEFAULT 0, criticality TEXT,          -- [v3]
    UNIQUE (server_id, qualified_name));
CREATE TABLE IF NOT EXISTS ssis_connection (
    ssis_connection_id INTEGER PRIMARY KEY, ssis_package_id INTEGER NOT NULL REFERENCES ssis_package(ssis_package_id),
    name TEXT, server TEXT, database_name TEXT, provider TEXT, UNIQUE (ssis_package_id, name, server, database_name));
CREATE TABLE IF NOT EXISTS ssis_execution (
    execution_id INTEGER PRIMARY KEY, consumer_id INTEGER REFERENCES consumer(consumer_id),
    folder_name TEXT, project_name TEXT, package_name TEXT, status TEXT, start_time TEXT, end_time TEXT,
    duration_sec INTEGER, executed_as TEXT, server_name TEXT,
    UNIQUE (server_name, folder_name, project_name, package_name, start_time));
-- [v3] Runtime component inventory per SSIS package.
CREATE TABLE IF NOT EXISTS ssis_component (
    ssis_component_id INTEGER PRIMARY KEY,
    ssis_package_id INTEGER NOT NULL REFERENCES ssis_package(ssis_package_id),
    name TEXT, kind TEXT, type_name TEXT, publisher TEXT,
    is_third_party INTEGER DEFAULT 0, is_task_factory INTEGER DEFAULT 0,
    UNIQUE (ssis_package_id, name, type_name));
-- [v3] Manual assessment overrides (SSISDB compiled packages / explicit criticality).
CREATE TABLE IF NOT EXISTS package_assessment (
    package_qualified_name TEXT PRIMARY KEY,
    uses_task_factory INTEGER, business_service TEXT, criticality TEXT, rto TEXT, notes TEXT);
CREATE TABLE IF NOT EXISTS agent_job (
    agent_job_id INTEGER PRIMARY KEY, server_id INTEGER REFERENCES server(server_id), name TEXT,
    enabled INTEGER, category TEXT, owner TEXT, description TEXT, last_run_status TEXT,
    last_run_time TEXT, last_run_duration_sec INTEGER, UNIQUE (server_id, name));
CREATE TABLE IF NOT EXISTS agent_step (
    agent_step_id INTEGER PRIMARY KEY, agent_job_id INTEGER NOT NULL REFERENCES agent_job(agent_job_id),
    step_id INTEGER, step_name TEXT, subsystem TEXT, database_name TEXT, command TEXT,
    package_reference TEXT, package_source TEXT, UNIQUE (agent_job_id, step_id));
CREATE TABLE IF NOT EXISTS agent_schedule (
    agent_schedule_id INTEGER PRIMARY KEY, agent_job_id INTEGER NOT NULL REFERENCES agent_job(agent_job_id),
    name TEXT, frequency TEXT, enabled INTEGER, UNIQUE (agent_job_id, name));
CREATE TABLE IF NOT EXISTS agent_run (
    run_id INTEGER PRIMARY KEY, consumer_id INTEGER REFERENCES consumer(consumer_id), job_name TEXT,
    status TEXT, run_time TEXT, duration_sec INTEGER, server_name TEXT, UNIQUE (server_name, job_name, run_time));
-- 4. EA layer (with 12-layer architecture attributes)
CREATE TABLE IF NOT EXISTS capability (
    capability_id INTEGER PRIMARY KEY, name TEXT NOT NULL, parent_name TEXT, domain TEXT,
    description TEXT, UNIQUE (name));
CREATE TABLE IF NOT EXISTS application (
    application_id INTEGER PRIMARY KEY, name TEXT NOT NULL,
    business_owner TEXT, technical_owner TEXT, lifecycle TEXT, investment_class TEXT, description TEXT,
    value_stream TEXT, business_value TEXT, technical_health TEXT, security_posture TEXT,
    info_gov_status TEXT, integration_health TEXT, data_domains TEXT,
    UNIQUE (name));
CREATE TABLE IF NOT EXISTS capability_application (
    capability_id INTEGER NOT NULL REFERENCES capability(capability_id),
    application_id INTEGER NOT NULL REFERENCES application(application_id),
    PRIMARY KEY (capability_id, application_id));
CREATE TABLE IF NOT EXISTS application_database (
    application_id INTEGER NOT NULL REFERENCES application(application_id),
    database_id INTEGER REFERENCES database(database_id),
    database_name TEXT,
    PRIMARY KEY (application_id, database_name));
-- 4b. Cross-cutting concerns
CREATE TABLE IF NOT EXISTS concern (
    concern_id INTEGER PRIMARY KEY, name TEXT NOT NULL, category TEXT NOT NULL,
    description TEXT, tool TEXT, parent_name TEXT, UNIQUE (category, name));
CREATE TABLE IF NOT EXISTS concern_assignment (
    concern_id INTEGER NOT NULL REFERENCES concern(concern_id),
    target_type TEXT NOT NULL, target_name TEXT NOT NULL, database_name TEXT NOT NULL DEFAULT '',
    PRIMARY KEY (concern_id, target_type, target_name, database_name));
-- 6. Physical infrastructure (Location -> Rack -> Host -> Server)
CREATE TABLE IF NOT EXISTS location (
    location_id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE,
    site_type TEXT, address TEXT, city TEXT, region TEXT, notes TEXT);
CREATE TABLE IF NOT EXISTS rack (
    rack_id INTEGER PRIMARY KEY, location_name TEXT NOT NULL, name TEXT NOT NULL,
    row_label TEXT, notes TEXT, UNIQUE (location_name, name));
CREATE TABLE IF NOT EXISTS host (
    host_id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE, location_name TEXT, rack_name TEXT,
    ip_address TEXT, os TEXT, cpu_count INTEGER, memory_gb REAL, is_virtual INTEGER DEFAULT 0,
    cluster TEXT, notes TEXT);
CREATE TABLE IF NOT EXISTS server_host (
    server_name TEXT PRIMARY KEY, host_name TEXT, ip_address TEXT);
-- 5. Unified knowledge graph
CREATE TABLE IF NOT EXISTS graph_node (
    node_id INTEGER PRIMARY KEY, node_type TEXT NOT NULL, node_key TEXT NOT NULL UNIQUE,
    label TEXT, server_name TEXT, database_name TEXT, ref_id INTEGER);
-- relationship_type ∈ {CONTAINS, DEPLOYS, USES, WRITES, EXECUTES, CONNECTS, REFERENCES,
--                       REALIZES, APPLIES_TO, HOSTS}
CREATE TABLE IF NOT EXISTS graph_edge (
    edge_id INTEGER PRIMARY KEY,
    source_node_id INTEGER NOT NULL REFERENCES graph_node(node_id),
    target_node_id INTEGER NOT NULL REFERENCES graph_node(node_id),
    relationship_type TEXT NOT NULL, confidence REAL DEFAULT 1.0, discovered_by TEXT DEFAULT 'scan',
    UNIQUE (source_node_id, target_node_id, relationship_type));
CREATE INDEX IF NOT EXISTS ix_objref_ctx   ON object_ref(context_id);
CREATE INDEX IF NOT EXISTS ix_objref_obj   ON object_ref(object_name);
CREATE INDEX IF NOT EXISTS ix_col_obj      ON db_column(object_id);
CREATE INDEX IF NOT EXISTS ix_obj_db       ON db_object(database_id);
CREATE INDEX IF NOT EXISTS ix_edge_src     ON graph_edge(source_node_id);
CREATE INDEX IF NOT EXISTS ix_edge_tgt     ON graph_edge(target_node_id);
CREATE INDEX IF NOT EXISTS ix_node_type    ON graph_node(node_type);
CREATE INDEX IF NOT EXISTS ix_comp_pkg     ON ssis_component(ssis_package_id);
CREATE INDEX IF NOT EXISTS ix_comp_tf      ON ssis_component(is_task_factory);
-- Analytic views
CREATE VIEW IF NOT EXISTS v_lineage AS
SELECT c.consumer_type, c.name AS consumer, c.parent_name, qc.context_name, qc.command_type,
    orf.server_name, orf.database_name, orf.schema_name, orf.object_name, orf.full_ref, orf.access_type
FROM object_ref orf JOIN query_context qc ON qc.context_id=orf.context_id JOIN consumer c ON c.consumer_id=qc.consumer_id;
CREATE VIEW IF NOT EXISTS v_cross_db_join AS
SELECT qc.context_id, c.consumer_type, c.name AS consumer, qc.context_name,
    COUNT(DISTINCT orf.database_name) AS db_count, GROUP_CONCAT(DISTINCT orf.database_name) AS databases,
    GROUP_CONCAT(DISTINCT orf.database_name||'.'||orf.schema_name||'.'||orf.object_name) AS objects
FROM object_ref orf JOIN query_context qc ON qc.context_id=orf.context_id JOIN consumer c ON c.consumer_id=qc.consumer_id
WHERE orf.database_name IS NOT NULL AND orf.database_name<>''
GROUP BY qc.context_id, c.consumer_type, c.name, qc.context_name HAVING COUNT(DISTINCT orf.database_name)>=2;
CREATE VIEW IF NOT EXISTS v_object_usage AS
SELECT orf.database_name, orf.schema_name, orf.object_name,
    COUNT(DISTINCT qc.consumer_id) AS consumer_count, GROUP_CONCAT(DISTINCT c.consumer_type) AS consumer_types
FROM object_ref orf JOIN query_context qc ON qc.context_id=orf.context_id JOIN consumer c ON c.consumer_id=qc.consumer_id
GROUP BY orf.database_name, orf.schema_name, orf.object_name;
CREATE VIEW IF NOT EXISTS v_graph_db_node AS
SELECT COALESCE(orf.server_name,'(unknown)') AS server_name, orf.database_name,
    COUNT(*) AS ref_count, COUNT(DISTINCT orf.object_name) AS object_count, COUNT(DISTINCT qc.consumer_id) AS consumer_count
FROM object_ref orf JOIN query_context qc ON qc.context_id=orf.context_id
WHERE orf.database_name IS NOT NULL AND orf.database_name<>''
GROUP BY COALESCE(orf.server_name,'(unknown)'), orf.database_name;
CREATE VIEW IF NOT EXISTS v_graph_db_edge AS
WITH pairs AS (SELECT DISTINCT a.context_id,
    COALESCE(a.server_name,'(unknown)') AS srv_a, a.database_name AS db_a,
    COALESCE(b.server_name,'(unknown)') AS srv_b, b.database_name AS db_b
  FROM object_ref a JOIN object_ref b ON a.context_id=b.context_id
    AND (COALESCE(a.server_name,'(unknown)')||'|'||a.database_name)<(COALESCE(b.server_name,'(unknown)')||'|'||b.database_name)
  WHERE a.database_name IS NOT NULL AND a.database_name<>'' AND b.database_name IS NOT NULL AND b.database_name<>'')
SELECT srv_a, db_a, srv_b, db_b, COUNT(DISTINCT context_id) AS weight,
    CASE WHEN srv_a<>srv_b THEN 1 ELSE 0 END AS cross_server FROM pairs GROUP BY srv_a, db_a, srv_b, db_b;
-- Knowledge-graph + EA JSON views
CREATE VIEW IF NOT EXISTS v_json_knowledge_graph AS
SELECT json_object(
  'nodes',(SELECT json_group_array(json_object('id', node_key, 'type', node_type, 'label', label,
        'server', server_name, 'database', database_name)) FROM graph_node),
  'links',(SELECT json_group_array(json_object('source', sn.node_key, 'target', tn.node_key, 'type', e.relationship_type,
        'confidence', e.confidence, 'by', e.discovered_by))
      FROM graph_edge e JOIN graph_node sn ON sn.node_id=e.source_node_id JOIN graph_node tn ON tn.node_id=e.target_node_id)) AS json;
CREATE VIEW IF NOT EXISTS v_json_applications AS
SELECT json_group_array(json_object(
  'id', a.application_id, 'name', a.name, 'businessOwner', a.business_owner, 'technicalOwner', a.technical_owner,
  'lifecycle', a.lifecycle, 'investment', a.investment_class,
  'valueStream', a.value_stream, 'businessValue', a.business_value, 'technicalHealth', a.technical_health,
  'securityPosture', a.security_posture, 'infoGovStatus', a.info_gov_status, 'integrationHealth', a.integration_health,
  'dataDomains', a.data_domains,
  'databases',(SELECT json_group_array(database_name) FROM application_database ad WHERE ad.application_id=a.application_id),
  'capabilities',(SELECT json_group_array(c.name) FROM capability_application ca JOIN capability c ON c.capability_id=ca.capability_id WHERE ca.application_id=a.application_id))) AS json
FROM application a;
CREATE VIEW IF NOT EXISTS v_json_capabilities AS
SELECT json_group_array(json_object('id', c.capability_id, 'name', c.name, 'parent', c.parent_name, 'domain', c.domain,
  'applications',(SELECT json_group_array(a.name) FROM capability_application ca JOIN application a ON a.application_id=ca.application_id WHERE ca.capability_id=c.capability_id))) AS json
FROM capability c;
CREATE VIEW IF NOT EXISTS v_json_concerns AS
SELECT json_group_array(json_object('id', c.concern_id, 'name', c.name, 'category', c.category,
  'description', c.description, 'tool', c.tool, 'parent', c.parent_name,
  'appliesTo',(SELECT json_group_array(json_object('type', ca.target_type, 'name', ca.target_name, 'database', ca.database_name))
               FROM concern_assignment ca WHERE ca.concern_id=c.concern_id))) AS json
FROM concern c;
CREATE VIEW IF NOT EXISTS v_json_infrastructure AS
SELECT json_group_array(json_object(
  'location', l.name, 'siteType', l.site_type, 'city', l.city, 'region', l.region,
  'racks', (
    SELECT json_group_array(json_object(
      'rack', rk.name,
      'hosts', (
        SELECT json_group_array(json_object(
          'host', h.name, 'ip', h.ip_address, 'os', h.os, 'virtual', h.is_virtual, 'cluster', h.cluster,
          'servers', (SELECT json_group_array(sh.server_name) FROM server_host sh WHERE sh.host_name = h.name)
        ))
        FROM host h WHERE h.location_name = l.name AND h.rack_name = rk.name
      )
    ))
    FROM rack rk WHERE rk.location_name = l.name
  )
)) AS json
FROM location l;
CREATE VIEW IF NOT EXISTS v_json_graph AS
SELECT json_object('generated', datetime('now'),
  'nodes',(SELECT json_group_array(json_object('id',server_name||'.'||database_name,'server',server_name,
       'database',database_name,'objects',object_count,'consumers',consumer_count,'refs',ref_count)) FROM v_graph_db_node),
  'links',(SELECT json_group_array(json_object('source',srv_a||'.'||db_a,'target',srv_b||'.'||db_b,
       'weight',weight,'crossServer',cross_server)) FROM v_graph_db_edge)) AS json;
CREATE VIEW IF NOT EXISTS v_json_inventory AS
SELECT json_group_array(json_object('server',s.name,'edition',s.edition,'version',s.product_version,
  'host',s.host_name,'ip',s.ip_address,
  'databases',(SELECT json_group_array(json_object('name',d.name,'owner',d.owner,'sizeMb',d.size_mb,'isSsrs',d.is_ssrs_catalog,
     'tables',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='Table'),
     'views',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='View'),
     'procs',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='Procedure'),
     'funcs',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='Function')))
    FROM database d WHERE d.server_id=s.server_id))) AS json FROM server s;
CREATE VIEW IF NOT EXISTS v_json_cross_db AS
SELECT json_group_array(json_object('consumer',consumer,'type',consumer_type,'databases',databases,'objects',objects)) AS json FROM v_cross_db_join;
CREATE VIEW IF NOT EXISTS v_json_object_usage AS
SELECT json_group_array(json_object('database',database_name,'schema',schema_name,'object',object_name,
  'consumers',consumer_count,'types',consumer_types)) AS json FROM v_object_usage;
-- =====================================================================
-- 8. Assessment views  [v3]  — Task Factory / runtime + business services
--    business services resolved via graph: package -WRITES/USES-> Database
--    <-DEPLOYS- Application <-REALIZES- Capability
-- =====================================================================
CREATE VIEW IF NOT EXISTS v_json_assessment AS
SELECT json_group_array(json_object(
  'package', p.qualified_name, 'name', p.name, 'server', s.name,
  'usesTaskFactory', p.uses_task_factory, 'criticality', p.criticality,
  'thirdParty', (SELECT json_group_array(DISTINCT c.publisher) FROM ssis_component c
        WHERE c.ssis_package_id=p.ssis_package_id AND c.is_third_party=1),
  'taskFactoryComponents', (SELECT json_group_array(c.name) FROM ssis_component c
        WHERE c.ssis_package_id=p.ssis_package_id AND c.is_task_factory=1),
  'targetDatabases', (SELECT json_group_array(DISTINCT tn.database_name)
        FROM graph_node pn JOIN graph_edge e ON e.source_node_id=pn.node_id AND e.relationship_type IN ('WRITES','USES')
        JOIN graph_node tn ON tn.node_id=e.target_node_id AND tn.node_type='Database'
        WHERE pn.node_key='pkg:'||s.name||':'||p.qualified_name),
  'applications', (SELECT json_group_array(DISTINCT appn.label)
        FROM graph_node pn JOIN graph_edge e ON e.source_node_id=pn.node_id AND e.relationship_type IN ('WRITES','USES')
        JOIN graph_node dbn ON dbn.node_id=e.target_node_id AND dbn.node_type='Database'
        JOIN graph_edge e2 ON e2.target_node_id=dbn.node_id AND e2.relationship_type='DEPLOYS'
        JOIN graph_node appn ON appn.node_id=e2.source_node_id AND appn.node_type='Application'
        WHERE pn.node_key='pkg:'||s.name||':'||p.qualified_name),
  'capabilities', (SELECT json_group_array(DISTINCT capn.label)
        FROM graph_node pn JOIN graph_edge e ON e.source_node_id=pn.node_id AND e.relationship_type IN ('WRITES','USES')
        JOIN graph_node dbn ON dbn.node_id=e.target_node_id AND dbn.node_type='Database'
        JOIN graph_edge e2 ON e2.target_node_id=dbn.node_id AND e2.relationship_type='DEPLOYS'
        JOIN graph_node appn ON appn.node_id=e2.source_node_id AND appn.node_type='Application'
        JOIN graph_edge e3 ON e3.target_node_id=appn.node_id AND e3.relationship_type='REALIZES'
        JOIN graph_node capn ON capn.node_id=e3.source_node_id AND capn.node_type='Capability'
        WHERE pn.node_key='pkg:'||s.name||':'||p.qualified_name),
  'highValue', (SELECT MAX(CASE WHEN a.business_value='High' THEN 1 ELSE 0 END)
        FROM graph_node pn JOIN graph_edge e ON e.source_node_id=pn.node_id AND e.relationship_type IN ('WRITES','USES')
        JOIN graph_node dbn ON dbn.node_id=e.target_node_id AND dbn.node_type='Database'
        JOIN graph_edge e2 ON e2.target_node_id=dbn.node_id AND e2.relationship_type='DEPLOYS'
        JOIN graph_node appn ON appn.node_id=e2.source_node_id AND appn.node_type='Application'
        JOIN application a ON a.name=appn.label
        WHERE pn.node_key='pkg:'||s.name||':'||p.qualified_name),
  'executions', (SELECT COUNT(*) FROM ssis_execution x WHERE x.package_name=p.name),
  'failures', (SELECT COUNT(*) FROM ssis_execution x WHERE x.package_name=p.name AND x.status='Failed'),
  'businessService', (SELECT pa.business_service FROM package_assessment pa WHERE pa.package_qualified_name=p.qualified_name),
  'rto', (SELECT pa.rto FROM package_assessment pa WHERE pa.package_qualified_name=p.qualified_name)
)) AS json
FROM ssis_package p JOIN server s ON s.server_id=p.server_id;
CREATE VIEW IF NOT EXISTS v_json_taskfactory AS
SELECT json_object(
  'packages', (SELECT COUNT(DISTINCT ssis_package_id) FROM ssis_component WHERE is_task_factory=1),
  'components', (SELECT COUNT(*) FROM ssis_component WHERE is_task_factory=1),
  'byPackage', (SELECT json_group_array(json_object('package', p.qualified_name,
        'components', (SELECT json_group_array(c2.name) FROM ssis_component c2
                       WHERE c2.ssis_package_id=p.ssis_package_id AND c2.is_task_factory=1)))
     FROM ssis_package p WHERE p.ssis_package_id IN (SELECT ssis_package_id FROM ssis_component WHERE is_task_factory=1))
) AS json;
";
}
