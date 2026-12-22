using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

/// <summary>Replays the first response when a POST is retried with the same Idempotency-Key.</summary>
public sealed class IdempotencyMiddleware(RequestDelegate next)
{
    private sealed record Entry(string Fingerprint, DateTimeOffset Expires, Saved? Response);
    private sealed record Saved(int Status, string? ContentType, string? Location, byte[] Body);

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private readonly ConcurrentDictionary<string, Entry> _store = new();
    private long _nextSweep;

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        string key = request.Headers["Idempotency-Key"].ToString();

        if (!HttpMethods.IsPost(request.Method) || key.Length == 0)
        {
            await next(context);
            return;
        }
        if (key.Length > 128)
        {
            await Reject(context, 400, "Idempotency-Key is too long.");
            return;
        }

        Sweep();

        // Keys are scoped to the user, so one user cannot read another's response.
        var scopedKey = $"{context.User.Identity?.Name}\n{key}";
        var fingerprint = await FingerprintAsync(request);
        var pending = new Entry(fingerprint, DateTimeOffset.UtcNow + Lifetime, null);

        var entry = _store.GetOrAdd(scopedKey, pending);
        if (!ReferenceEquals(entry, pending))
        {
            if (entry.Fingerprint != fingerprint)
                await Reject(context, 422, "Key was already used for a different request.");
            else if (entry.Response is null)
                await Reject(context, 409, "The first request is still being processed.");
            else
                await ReplayAsync(context, entry.Response);
            return;
        }

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        var saved = false;
        try
        {
            await next(context);

            var response = context.Response;
            if (response.StatusCode < 500) // server errors stay retryable
            {
                _store[scopedKey] = pending with
                {
                    Response = new Saved(response.StatusCode, response.ContentType,
                        response.Headers.Location, buffer.ToArray())
                };
                saved = true;
            }

            buffer.Position = 0;
            await buffer.CopyToAsync(original);
        }
        finally
        {
            context.Response.Body = original;
            if (!saved) _store.TryRemove(scopedKey, out _);
        }
    }

    private static async Task<string> FingerprintAsync(HttpRequest request)
    {
        request.EnableBuffering();
        using var data = new MemoryStream();
        data.Write(Encoding.UTF8.GetBytes($"{request.Path}{request.QueryString}\n"));
        await request.Body.CopyToAsync(data);
        request.Body.Position = 0;
        return Convert.ToHexString(SHA256.HashData(data.ToArray()));
    }

    private static async Task ReplayAsync(HttpContext context, Saved saved)
    {
        var response = context.Response;
        response.StatusCode = saved.Status;
        response.ContentType = saved.ContentType;
        if (saved.Location is not null) response.Headers.Location = saved.Location;
        response.Headers["Idempotency-Replayed"] = "true";
        await response.Body.WriteAsync(saved.Body);
    }

    private static Task Reject(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { error = message });
    }

    private void Sweep()
    {
        var now = DateTimeOffset.UtcNow;
        var due = Interlocked.Read(ref _nextSweep);
        if (now.Ticks < due ||
            Interlocked.CompareExchange(ref _nextSweep, now.AddMinutes(1).Ticks, due) != due)
            return;

        foreach (var pair in _store)
            if (pair.Value.Expires < now && pair.Value.Response is not null)
                _store.TryRemove(pair);
    }
}
