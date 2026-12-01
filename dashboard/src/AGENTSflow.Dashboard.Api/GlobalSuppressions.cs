using System.Diagnostics.CodeAnalysis;

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Private PRAGMA table_info helper invoked only with hardcoded internal SQLite table names.",
    Scope = "member",
    Target = "~M:AGENTSflow.Dashboard.Api.Providers.SwarmBusProvider.GetTableColumns(Microsoft.Data.Sqlite.SqliteConnection,System.String)~System.Collections.Generic.HashSet{System.String}")]

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Private PRAGMA table_info helper invoked only with hardcoded internal SQLite table names.",
    Scope = "member",
    Target = "~M:AGENTSflow.Dashboard.Api.Providers.SwarmBusProvider.TableHasColumn(Microsoft.Data.Sqlite.SqliteConnection,System.String,System.String)~System.Boolean")]
