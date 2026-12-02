using System.Diagnostics.CodeAnalysis;

[assembly: SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Test-only fixture helper that executes static DDL/DML against temporary local SQLite databases.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Tests.TempBusFixture.ExecuteRawSql(System.String,System.String)")]

[assembly: SuppressMessage(
    "Security",
    "CA5350:Do Not Use Weak Cryptographic Algorithms",
    Justification = "RFC 6455 Section 4.2.2 mandates SHA-1 to compute Sec-WebSocket-Accept in the loopback WebSocket test server.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Tests.CodexWakeDispatcherTests.WebSocketSessionIdleTurnStartParsesNestedTurnIdOverLoopbackWebSocket~System.Threading.Tasks.Task")]
