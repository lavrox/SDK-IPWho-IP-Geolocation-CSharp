# Changelog

## [1.0.0] - First NuGet release candidate

- Provide `LookupAsync`, `MeAsync`, and `BulkAsync` for the IPWho API.
- Read flat and legacy nested bulk results in response order, retaining per-row error codes and messages.
- Send API keys in the Authorization header. Redact keys in SDK error diagnostics.

The initial source revision declared 1.0.0 on 2026-08-15.
