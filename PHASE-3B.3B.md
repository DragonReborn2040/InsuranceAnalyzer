# Phase 3B.3B — OpenAI resilience

OpenAI remains disabled by default. No UI, persistence or PDF/OCR changes.

## Configuration
All settings are under AiExtraction:OpenAI. Credentials remain in local user secrets.

| Setting | Default | Valid range |
|---|---:|---:|
| MaxRetries | 2 | 0–3 |
| TimeoutSeconds | 120 | 1–600 |
| MaxPages | 100 | 1–500 |
| MaxPageDataBytes | 512000 | 1–2000000 |
| MaxResponseBytes | 1000000 | 1–4000000 |
| MaxOutputTokens | 16000 | 1–32000 |

Only enabled OpenAI configurations require these limits. Retry ownership is exclusively
the SDK pipeline; the provider makes one transport call. A linked cancellation token
bounds the transport operation including SDK retry waits. Caller cancellation remains
cancellation, not a timeout. Transport implementations must honor cancellation.

The page-data limit is UTF-8 bytes of serialized page JSON, including metadata and
escaping; it is not a model token or entire HTTP request limit. The response limit
is checked after SDK materialization, before JSON validation. Oversize input is
rejected, never silently truncated. Output token cap is sent to the SDK.

Known API and response failures are reported as AiExtractionException with a fixed
message, Kind and optional HTTP status; no service exception is attached. Invalid
request arguments and programming errors remain distinct. No raw request/response
logging is introduced. Applications should log only safe failure category/status,
not SDK payloads or exception bodies. Usage accounting/privacy controls follow in 3B.3C.

Retries may incur additional API charges; the SDK retry count can be set to zero.
These tests simulate provider failures, not live API calls.
