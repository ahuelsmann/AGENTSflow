using System.Diagnostics.CodeAnalysis;

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Private helper invoked only with constant internal schema/migration SQL literals.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ReadColumnById(Microsoft.Data.Sqlite.SqliteConnection,System.String)~System.Collections.Generic.Dictionary{System.Int64,System.String}")]

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Private helper invoked only with constant internal schema/migration SQL literals.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ReadNullableIntColumnById(Microsoft.Data.Sqlite.SqliteConnection,System.String)~System.Collections.Generic.Dictionary{System.Int64,System.Nullable{System.Int32}}")]

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "CommandText selects between two hardcoded SQL literals based on legacy table column presence.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ReadLegacyLocks(Microsoft.Data.Sqlite.SqliteConnection)~System.Collections.Generic.List{AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.LegacyLockRow}")]

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "CommandText selects between two hardcoded SQL literals based on legacy table column presence.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ReadLegacyReviewClaims(Microsoft.Data.Sqlite.SqliteConnection)~System.Collections.Generic.List{AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.LegacyReviewClaimRow}")]

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "CommandText selects between two hardcoded SQL literals based on legacy table column presence.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ReadLegacyWorkQueue(Microsoft.Data.Sqlite.SqliteConnection)~System.Collections.Generic.List{AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.LegacyWorkQueueRow}")]

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "CommandText selects between two hardcoded SQL literals based on legacy table column presence.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ReadLegacyMeta(Microsoft.Data.Sqlite.SqliteConnection)~System.Collections.Generic.List{AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.LegacyMetaRow}")]

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Private DDL/PRAGMA helper invoked only with constant internal SQLite schema statements.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ExecuteNonQuery(Microsoft.Data.Sqlite.SqliteConnection,System.String)")]

[assembly: SuppressMessage(
    "Security",
    "CA5394:Do not use insecure randomness",
    Justification = "Random.Shared is used strictly for non-cryptographic SQLite busy-retry backoff jitter.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Core.Store.SwarmBusStore.ComputeRetryDelayMs(System.Int32)~System.Int32")]
