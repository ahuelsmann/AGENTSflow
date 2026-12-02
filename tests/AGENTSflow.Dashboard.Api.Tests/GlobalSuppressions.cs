using System.Diagnostics.CodeAnalysis;

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Test-only fixture helper that seeds temporary local SQLite schemas from static test DDL/DML.",
    Scope = "member",
    Target = "~M:AGENTSflow.Dashboard.Api.Tests.TempDashboardFixture.CreateSqliteDb(System.String,System.String)")]
