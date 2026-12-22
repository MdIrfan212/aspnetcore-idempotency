# ASP.NET Core Idempotency Middleware

Stop duplicate orders and payments when a client retries a `POST` request.

## How it works

| Situation | Result |
|---|---|
| First request with a key | Runs normally, response is saved for 24 hours |
| Same key, same request | Saved response is replayed |
| Same key, different request | `422` |
| Same key while the first is still running | `409` |
| Server error (5xx) or exception | Nothing saved, safe to retry |

Requests without an `Idempotency-Key` header are not affected.

## Run it

Requires the .NET SDK.

    dotnet run --urls http://localhost:5000

Send this twice (in Windows PowerShell, use `curl.exe` from Git Bash):

    curl -i -X POST http://localhost:5000/orders \
      -H "Content-Type: application/json" \
      -H "Idempotency-Key: abc-123" \
      -d '{"item":"Keyboard","quantity":1}'

The second response has the same order id and `Idempotency-Replayed: true`.

## Limitations

- Storage is in memory: it is lost on restart, is not shared between servers, and has no size limit. Use Redis or a database in production.
- Register it after authentication so keys are scoped per user.
- Only the status, body, `Content-Type` and `Location` are replayed.

If this helped you, a star is appreciated.
