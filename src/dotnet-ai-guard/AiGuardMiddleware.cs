using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace AiGuard;

/// <summary>
/// ASP.NET Core middleware that inspects incoming request bodies for prompt injection
/// and redacts PII before the request reaches downstream handlers.
/// </summary>
public sealed partial class AiGuardMiddleware
{
    /// <summary>Key under which the <see cref="InjectionVerdict"/> is stored in <see cref="HttpContext.Items"/>.</summary>
    public const string VerdictItemKey = "AiGuard.InjectionVerdict";

    /// <summary>Key under which the <see cref="RedactionResult"/> is stored in <see cref="HttpContext.Items"/>.</summary>
    public const string RedactionItemKey = "AiGuard.RedactionResult";

    private readonly RequestDelegate _next;
    private readonly IPromptInjectionDetector _detector;
    private readonly IPiiRedactor _redactor;
    private readonly IOptionsMonitor<AiGuardOptions> _options;
    private readonly ILogger<AiGuardMiddleware> _logger;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request body exceeds MaxBodyBytes ({MaxBodyBytes}), passing through unmodified")]
    private partial void LogBodyTooLarge(long maxBodyBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prompt injection detected (score={Score}): {Signals}")]
    private partial void LogInjectionDetected(double score, string signals);

    [LoggerMessage(Level = LogLevel.Information, Message = "Redacted {Count} PII entities from request body")]
    private partial void LogPiiRedacted(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Redacted {Count} PII entities from response body")]
    private partial void LogResponsePiiRedacted(int count);

    /// <summary>
    /// Creates a new instance of the middleware.
    /// </summary>
    public AiGuardMiddleware(
        RequestDelegate next,
        IPromptInjectionDetector detector,
        IPiiRedactor redactor,
        IOptionsMonitor<AiGuardOptions> options,
        ILogger<AiGuardMiddleware> logger)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Processes the request: buffers the body, runs detection and redaction, then either blocks,
    /// flags or rewrites the request according to <see cref="AiGuardOptions.OnInjection"/>.
    /// </summary>
    /// <param name="context">The current HTTP context.</param>
    /// <returns>A task that completes when the request has been processed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public Task InvokeAsync(HttpContext context)
    {
        // Validate synchronously, before any await, so a null context throws at the call site.
        ArgumentNullException.ThrowIfNull(context);

        return InvokeCoreAsync(context);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="path"/> equals a prefix or continues it after a '/'
    /// segment boundary, so "/api/chat" matches "/api/chat/x" but not "/api/chatter". A trailing '/' on a prefix is ignored.
    /// </summary>
    private static bool MatchesAnyPrefix(PathString path, IList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            var trimmed = prefix.TrimEnd('/');
            if (trimmed.Length == 0 || path.StartsWithSegments(new PathString(trimmed), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private async Task InvokeCoreAsync(HttpContext context)
    {
        var opts = _options.CurrentValue;

        // Only process requests whose method has a body (POST, PUT, PATCH)
        if (!HttpMethods.IsPost(context.Request.Method) &&
            !HttpMethods.IsPut(context.Request.Method) &&
            !HttpMethods.IsPatch(context.Request.Method))
        {
            await _next(context);
            return;
        }

        // PathPrefixes filter: if configured, only apply to matching paths
        if (opts.PathPrefixes.Count > 0 && !MatchesAnyPrefix(context.Request.Path, opts.PathPrefixes))
        {
            await _next(context);
            return;
        }

        // Only text-like payloads are inspected; binary bodies would be corrupted by UTF-8 decode/re-encode
        if (!IsInspectableContentType(context.Request.ContentType))
        {
            await _next(context);
            return;
        }

        // Buffer the request body up to MaxBodyBytes; RequestBodyReader rewinds the stream when it returns null
        var body = await RequestBodyReader.ReadAsync(context.Request, opts.MaxBodyBytes, context.RequestAborted);

        if (body is null)
        {
            LogBodyTooLarge(opts.MaxBodyBytes);
            await _next(context);
            return;
        }

        if (string.IsNullOrEmpty(body))
        {
            await _next(context);
            return;
        }

        // InspectedFields applies only to JSON bodies. Invalid JSON, or JSON with no selected string, yields no values
        // (JsonFieldExtractor.Extract returns an empty list) and falls back to scanning the whole body.
        IReadOnlyList<string> inspectedValues = opts.InspectedFields.Count > 0 && IsJsonContentType(context.Request.ContentType)
            ? JsonFieldExtractor.Extract(body, opts.InspectedFields)
            : [];

        if (inspectedValues.Count > 0)
        {
            var rewritten = await InspectJsonFieldsAsync(context, body, inspectedValues, opts);
            if (rewritten is null)
            {
                return;
            }

            body = rewritten;
        }
        else
        {
            // Prompt injection detection
            var verdict = await _detector.DetectAsync(body, context.RequestAborted);

            if (verdict.IsInjection)
            {
                LogInjectionDetected(verdict.Score, string.Join(", ", verdict.Signals.Select(s => s.RuleId)));

                switch (opts.OnInjection)
                {
                    case GuardAction.Block:
                        context.Response.StatusCode = opts.BlockedStatusCode;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsync("{\"error\":\"prompt_injection_detected\"}");
                        return;

                    case GuardAction.Flag:
                        context.Items[VerdictItemKey] = verdict;
                        break;

                    case GuardAction.Sanitize:
                        // Spans are relative to the normalized text, so they are removed from that same text.
                        body = RemoveSpans(InjectionTextNormalizer.Normalize(body), verdict.Signals);
                        context.Items[VerdictItemKey] = verdict;
                        break;
                }
            }

            // PII redaction
            if (opts.RedactCategories != PiiCategory.None)
            {
                var redaction = await _redactor.RedactAsync(body, context.RequestAborted);
                if (redaction.HasRedactions)
                {
                    body = redaction.RedactedText;
                    context.Items[RedactionItemKey] = redaction;
                    LogPiiRedacted(redaction.Entities.Count);
                }
            }
        }

        // Replace the request body with the processed version
        RequestBodyReader.ReplaceBody(context.Request, body);

        if (opts.RedactResponses && opts.RedactCategories != PiiCategory.None)
        {
            await InvokeWithResponseRedactionAsync(context, opts);
        }
        else
        {
            await _next(context);
        }
    }

    /// <summary>
    /// Runs detection, sanitization and PII redaction over the strings selected by <see cref="AiGuardOptions.InspectedFields"/>
    /// and returns the body with only those strings rewritten. Each string is scanned on its own. The field verdicts are
    /// combined by noisy-OR over all fields, so independent weak signals in different fields add up; a request is an
    /// injection when the combined score reaches <see cref="AiGuardOptions.InjectionThreshold"/>. Spans in the verdict and
    /// in the stored redaction result index into the individual field value, not into the body.
    /// </summary>
    /// <param name="context">The current HTTP context; receives the response when the request is blocked.</param>
    /// <param name="body">The raw JSON body, as read from the request.</param>
    /// <param name="inspected">The selected string values, in the order <see cref="JsonFieldExtractor.Rewrite"/> visits them.</param>
    /// <param name="opts">The options snapshot for this request.</param>
    /// <returns>
    /// The body with the changed fields replaced, or <paramref name="body"/> when no field changed. Returns
    /// <see langword="null"/> when the request was blocked and the response has been written.
    /// </returns>
    private async Task<string?> InspectJsonFieldsAsync(
        HttpContext context,
        string body,
        IReadOnlyList<string> inspected,
        AiGuardOptions opts)
    {
        var ct = context.RequestAborted;
        var fieldVerdicts = new InjectionVerdict[inspected.Count];
        var signals = new List<InjectionSignal>();
        var complement = 1d;

        for (var i = 0; i < inspected.Count; i++)
        {
            fieldVerdicts[i] = await _detector.DetectAsync(inspected[i], ct);
            signals.AddRange(fieldVerdicts[i].Signals);
            complement *= 1d - fieldVerdicts[i].Score;
        }

        var score = Math.Clamp(1d - complement, 0d, 1d);
        var verdict = new InjectionVerdict(signals.Count > 0 && score >= opts.InjectionThreshold, score, signals);
        var values = inspected.ToArray();

        if (verdict.IsInjection)
        {
            LogInjectionDetected(verdict.Score, string.Join(", ", signals.Select(s => s.RuleId)));

            switch (opts.OnInjection)
            {
                case GuardAction.Block:
                    context.Response.StatusCode = opts.BlockedStatusCode;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync("{\"error\":\"prompt_injection_detected\"}");
                    return null;

                case GuardAction.Flag:
                    context.Items[VerdictItemKey] = verdict;
                    break;

                case GuardAction.Sanitize:
                    // Only fields that matched are sanitized; each field's spans index into its own normalized text.
                    for (var i = 0; i < values.Length; i++)
                    {
                        if (fieldVerdicts[i].Signals.Count > 0)
                        {
                            values[i] = RemoveSpans(InjectionTextNormalizer.Normalize(values[i]), fieldVerdicts[i].Signals);
                        }
                    }

                    context.Items[VerdictItemKey] = verdict;
                    break;
            }
        }

        var entities = new List<PiiEntity>();
        if (opts.RedactCategories != PiiCategory.None)
        {
            for (var i = 0; i < values.Length; i++)
            {
                var redaction = await _redactor.RedactAsync(values[i], ct);
                if (redaction.HasRedactions)
                {
                    values[i] = redaction.RedactedText;
                    entities.AddRange(redaction.Entities);
                }
            }
        }

        var changed = false;
        for (var i = 0; i < values.Length && !changed; i++)
        {
            changed = !string.Equals(values[i], inspected[i], StringComparison.Ordinal);
        }

        if (!changed)
        {
            return body;
        }

        // JsonFieldExtractor.Extract and Rewrite visit the same sites in the same order, so the counter lines up
        // each replacement with the value it was computed from. The body is already valid JSON, so Rewrite cannot throw.
        var next = 0;
        var rewritten = JsonFieldExtractor.Rewrite(body, opts.InspectedFields, _ => values[next++]);

        if (entities.Count > 0)
        {
            context.Items[RedactionItemKey] = new RedactionResult(rewritten, entities);
            LogPiiRedacted(entities.Count);
        }

        return rewritten;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the media type (ignoring parameters such as <c>charset</c>) is <c>application/json</c>.
    /// </summary>
    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var separator = contentType.IndexOf(';');
        var mediaType = (separator >= 0 ? contentType.AsSpan(0, separator) : contentType.AsSpan()).Trim();

        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Removes the spans of <paramref name="signals"/> from <paramref name="normalized"/>. Signals without a span
    /// are ignored. Spans are sorted, overlapping and adjacent spans are merged, and the merged ranges are removed
    /// from end to start, so every character is removed at most once regardless of the order or overlap of the input.
    /// </summary>
    /// <param name="normalized">The text the spans refer to.</param>
    /// <param name="signals">Signals whose <see cref="InjectionSignal.Span"/> values index into <paramref name="normalized"/>.</param>
    /// <returns>The text with the spanned characters removed. Spans outside the text are clamped to it; empty spans are no-ops.</returns>
    internal static string RemoveSpans(string normalized, IReadOnlyList<InjectionSignal> signals)
    {
        var spans = new List<TextSpan>(signals.Count);
        foreach (var signal in signals)
        {
            if (signal.Span is { } span)
            {
                spans.Add(span);
            }
        }

        spans.Sort(static (a, b) => a.Start.CompareTo(b.Start));

        // Merged, disjoint, ascending ranges as [Start, End).
        var merged = new List<(int Start, int End)>(spans.Count);
        foreach (var span in spans)
        {
            var start = Math.Clamp(span.Start, 0, normalized.Length);
            var end = Math.Clamp(span.Start + span.Length, start, normalized.Length);

            if (end == start)
            {
                continue;
            }

            if (merged.Count > 0 && start <= merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, end));
            }
            else
            {
                merged.Add((start, end));
            }
        }

        if (merged.Count == 0)
        {
            return normalized;
        }

        var sb = new StringBuilder(normalized);
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            sb.Remove(merged[i].Start, merged[i].End - merged[i].Start);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Returns <see langword="true"/> when the media type (ignoring parameters such as <c>charset</c>) is
    /// <c>application/json</c>, <c>application/x-www-form-urlencoded</c>, or any <c>text/*</c> type.
    /// A missing or unparseable Content-Type returns <see langword="false"/>.
    /// </summary>
    private static bool IsInspectableContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var separator = contentType.IndexOf(';');
        var mediaType = (separator >= 0 ? contentType.AsSpan(0, separator) : contentType.AsSpan()).Trim();

        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
               mediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
               mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Invokes the next middleware while intercepting the response body to redact PII.
    /// When the response Content-Type starts with <c>application/json</c> or <c>text/</c> and Content-Encoding is
    /// absent or <c>identity</c>, the body is decoded with the Content-Type charset (UTF-8 when absent), redacted
    /// via <see cref="IPiiRedactor"/>, and re-encoded with the same charset. Any other body, including an encoded
    /// body or an unknown charset, is copied through byte-for-byte. Content-Length is set only while the response
    /// has not started.
    /// </summary>
    private async Task InvokeWithResponseRedactionAsync(HttpContext context, AiGuardOptions options)
    {
        var originalBody = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await _next(context);

            var contentType = context.Response.ContentType;
            var shouldRedact = contentType is not null &&
                (contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ||
                 contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) &&
                IsIdentityContentEncoding(context.Response.Headers[HeaderNames.ContentEncoding]);

            var encoding = shouldRedact ? ResolveResponseEncoding(contentType) : null;
            var bytes = buffer.ToArray();

            if (encoding is not null)
            {
                var redaction = await _redactor.RedactAsync(encoding.GetString(bytes), context.RequestAborted);

                if (redaction.HasRedactions)
                {
                    LogResponsePiiRedacted(redaction.Entities.Count);
                    bytes = encoding.GetBytes(redaction.RedactedText);
                }
            }

            if (!context.Response.HasStarted)
            {
                context.Response.ContentLength = bytes.Length;
            }

            await originalBody.WriteAsync(bytes);
        }
        finally
        {
            context.Response.Body = originalBody;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when no Content-Encoding coding other than <c>identity</c> is listed.
    /// An absent or empty header returns <see langword="true"/>.
    /// </summary>
    private static bool IsIdentityContentEncoding(StringValues contentEncoding)
    {
        foreach (var value in contentEncoding)
        {
            foreach (var coding in (value ?? string.Empty).Split(','))
            {
                var trimmed = coding.Trim();
                if (trimmed.Length > 0 && !trimmed.Equals("identity", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Returns the encoding named by the <c>charset</c> parameter of <paramref name="contentType"/>, or UTF-8 when the
    /// parameter is absent or the Content-Type cannot be parsed. Returns <see langword="null"/> when the named charset
    /// is not supported, so the caller can pass the body through without decoding it.
    /// </summary>
    private static Encoding? ResolveResponseEncoding(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var mediaType) || !mediaType.Charset.HasValue)
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(mediaType.Charset.Value.Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
