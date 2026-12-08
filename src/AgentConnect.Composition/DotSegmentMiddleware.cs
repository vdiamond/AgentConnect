using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgentConnect;

/// <summary>
/// Rejects a request whose raw target has a <c>.</c> or <c>..</c> path segment before routing. FR-45.
/// The check reads <see cref="IHttpRequestFeature.RawTarget"/>, which still has the segment after percent-decoding
/// would let the host normalize it into a different route. It also rejects the trailing-slash parent paths that
/// remain when an upstream proxy removes that dot segment before the request arrives. That second check looks at
/// the raw target, including the path of an absolute-form target, and at the decoded request path, and rejects
/// when either one matches. A match is a trailing slash right after a Tenant id, Workspace id, List id, or Member
/// email, or right after the literal <c>items</c>. Literal segments match without regard to case, because routing does too.
/// </summary>
public sealed class DotSegmentMiddleware
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DotSegmentMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next delegate.</param>
    public DotSegmentMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>
    /// Answers 400 <c>itemId: invalid</c> when any path segment is <c>.</c> or <c>..</c>, or when the path is a
    /// collapsed parent of such a segment, and does not call the rest of the pipeline.
    /// </summary>
    /// <param name="context">The HTTP context.</param>
    /// <returns>A task.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (DotSegmentRules.HasDotSegment(rawTarget))
        {
            await WriteAsync(context).ConfigureAwait(false);
            return;
        }

        if (DotSegmentRules.IsCollapsedParentPath(rawTarget) || DotSegmentRules.IsCollapsedParentPath(context.Request.Path.Value))
        {
            await WriteAsync(context).ConfigureAwait(false);
            return;
        }

        await _next(context).ConfigureAwait(false);
    }

    #region private

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly RequestDelegate _next;

    private static async Task WriteAsync(HttpContext context)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        var error = PlatformError.BadRequest("itemId: invalid");
        context.Response.StatusCode = error.StatusCode;
        context.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(context.Response.Body, new ErrorBody(error.Text), Json, context.RequestAborted).ConfigureAwait(false);
    }

    #endregion
}
