Here's how to launch the WebApp against the estate.db you just built from sql-qa01.contoso.com, so you can explore it visually.

The command

From the project root (the folder that contains both SqlDocumenter/ and WebApp/):

cd WebApp
set SQLDOC_DB=..\estate.db
dotnet run


Then open http://localhost:5000 in your browser.

SQLDOC_DB points the WebApp at the SQLite store. The ..\estate.db assumes estate.db was written to the project root. Adjust the path to wherever your run actually created it.

Cross-platform / shell variations

Windows PowerShell:

cd WebApp
$env:SQLDOC_DB = "..\estate.db"
dotnet run


One-liner (pass the path as an argument instead of an env var):

cd WebApp
dotnet run -- ..\estate.db


Absolute path (safest — works from anywhere):

$env:SQLDOC_DB = "C:\Tools\SqlDocumenter\estate.db"
cd WebApp; dotnet run

How it resolves the store

The WebApp looks for the database in this order, so any of the above works:

SQLDOC_DB environment variable
First CLI argument (dotnet run -- <path>)
appsettings.json → StorePath
Fallback: estate.db in the current directory
Verify it's connected
The console prints: Estate Dashboard reading store: ..\estate.db
Or hit the health endpoint: http://localhost:5000/healthz → { "ok": true, "store": "..\\estate.db", "exists": true }

If exists is false, the path is wrong — point SQLDOC_DB at the actual estate.db location.

What to explore for sql-qa01.contoso.com

Once it loads at http://localhost:5000:

Overview — the estate graph and summary cards for everything discovered on sql-qa01.contoso.com
Databases — drill into any table's columns, indexes, foreign keys
ER Diagram — pick a database, see its FK relationships; click a table → Impact Analysis
Impact Analysis — the payoff: click a table to see every report, package, job, and procedure that depends on it
Timelines — SSIS/Agent execution history
Search — jump to any table, column, report, package, or job

Read-only & safe: the WebApp opens the store with Mode=ReadOnly and has no SQL Server connection at all — it only reads the local estate.db file. Exploring the data this way never touches the server again.

To stop the app, press Ctrl+C in the terminal.

