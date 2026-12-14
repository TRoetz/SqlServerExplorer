Here's exactly how to run SQLDoc against sql-qa01.contoso.com using your Windows account. Since you're on Windows auth as CONTOSO\youruser, you simply omit --user/--password — the tool then uses Integrated Security and connects as your logged-in Windows identity automatically.

#### The command:
```
sqldoc --server sql-qa01.contoso.com --trust-cert --output sql-qa01-dictionary.md --sqlite estate.db
```

That single command will:

Connect to sql-qa01.contoso.com as CONTOSO\youruser (Windows/Integrated auth)
Document every user database (structure, procs, SSRS/SSIS/Agent)
Write sql-qa01-dictionary.md and persist everything to estate.db
First-time setup (build the tool)

You need the .NET 8 SDK installed, then build once:

```
cd SqlDocumenter
dotnet restore
dotnet build -c Release


# then run (from the project folder)
dotnet run -- --server sql-qa01.contoso.com --trust-cert --output sql-qa01-dictionary.md --sqlite estate.db
```

The -- separates dotnet run args from the tool's args. Once built, you can also call the compiled sqldoc.exe directly.

Notes for your environment
--trust-cert — your instances encrypt connections (Encrypt=True is the default). This flag trusts the server certificate, avoiding a handshake failure on self-signed/enterprise certs. Drop it only if your organisation has a fully trusted cert deployed.
Must run from your Windows session — because it uses Integrated auth, run it while logged in as CONTOSO\youruser (or in a process running under that identity) so the token flows through.
sql-qa01 = QA/Test? The name suggests a non-prod instance — ideal for a first run. It's fully read-only (only SELECT against system catalogs), so it's safe regardless.
Useful variations
# Scope to specific databases (faster first pass)
dotnet run -- --server sql-qa01.contoso.com --trust-cert --databases "AppDb1,StagingDb" --output qa01.md --sqlite estate.db

# Skip a detector if you lack rights (e.g. no msdb access)
dotnet run -- --server sql-qa01.contoso.com --trust-cert --no-agent --no-ssis --output qa01.md --sqlite estate.db

# Include system DBs too
dotnet run -- --server sql-qa01.contoso.com --trust-cert --include-system --output qa01.md --sqlite estate.db

Minimum permissions for CONTOSO\youruser on sql-qa01.contoso.com

You likely already have these, but for the full picture the account needs read grants:

-- Server level
GRANT VIEW ANY DEFINITION TO [CONTOSO\youruser];
GRANT VIEW ANY DATABASE  TO [CONTOSO\youruser];
-- Per database (row counts + proc bodies)
USE [YourDb];
GRANT VIEW DEFINITION     TO [CONTOSO\youruser];
GRANT VIEW DATABASE STATE TO [CONTOSO\youruser];
-- Optional automation layers
-- msdb: SQLAgentReaderRole (all Agent jobs); ReportServer/SSISDB: db_datareader / ssis_admin


If any layer is inaccessible, the tool degrades gracefully — it logs a note and continues rather than failing.

The console will show progress like * 'AppDb1' detected as an SSRS catalog, * SQL Server Agent detected, and finish with a summary of what was captured into estate.db.
