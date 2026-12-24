namespace Zero.Api;

internal static class SecurityHeaders
{
    // img-src の blob: は問診の画像のため（questionnaire-intake.md 17.4）。画像は fetch で取って blob: の URL で出し、患者を切り替えたら解放する。
    // blob: は同じオリジンの画面が作ったものだけを指す。外の画像は、これまでどおり読まない。
    private const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' blob:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";

    /// <summary>すべての応答に、ブラウザ側の基本的な防御を指示するヘッダーを付ける。</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            await next(context);
        });
}
