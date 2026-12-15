using System.Text;

var builder = WebApplication.CreateBuilder(args);

var ticketApiBaseUrl = builder.Configuration["TicketApi:BaseUrl"] ?? "http://localhost:5001";

builder.Services.AddHttpClient("TicketApi", client =>
{
    client.BaseAddress = new Uri(ticketApiBaseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(15);
});

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// Proxy helper: forwards requests from browser to TicketApi over Docker network (e.g. http://ticket-api:8080)
static async Task ProxyAsync(HttpContext ctx, IHttpClientFactory factory, HttpMethod method, string targetPath)
{
    var client = factory.CreateClient("TicketApi");
    using var request = new HttpRequestMessage(method, targetPath);

    if (ctx.Request.Headers.TryGetValue("X-Correlation-Id", out var correlationId) && !string.IsNullOrWhiteSpace(correlationId))
    {
        request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlationId.ToString());
    }

    if (method == HttpMethod.Post || method == HttpMethod.Put)
    {
        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(ctx.RequestAborted);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
    }

    try
    {
        using var response = await client.SendAsync(request, ctx.RequestAborted);
        ctx.Response.StatusCode = (int)response.StatusCode;
        ctx.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";

        if (response.Headers.TryGetValues("X-Correlation-Id", out var respCorrId))
        {
            ctx.Response.Headers["X-Correlation-Id"] = respCorrId.FirstOrDefault();
        }

        var content = await response.Content.ReadAsStringAsync(ctx.RequestAborted);
        await ctx.Response.WriteAsync(content, ctx.RequestAborted);
    }
    catch (Exception ex)
    {
        ctx.Response.StatusCode = StatusCodes.Status502BadGateway;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsJsonAsync(new
        {
            error = "Không thể kết nối tới Ticket API.",
            detail = ex.Message
        }, ctx.RequestAborted);
    }
}

app.MapGet("/api/health", (HttpContext ctx, IHttpClientFactory f) => ProxyAsync(ctx, f, HttpMethod.Get, "health"));
app.MapGet("/api/events", (HttpContext ctx, IHttpClientFactory f) => ProxyAsync(ctx, f, HttpMethod.Get, "events"));
app.MapGet("/api/events/{id:guid}", (Guid id, HttpContext ctx, IHttpClientFactory f) => ProxyAsync(ctx, f, HttpMethod.Get, $"events/{id}"));
app.MapPost("/api/bookings", (HttpContext ctx, IHttpClientFactory f) => ProxyAsync(ctx, f, HttpMethod.Post, "bookings"));
app.MapGet("/api/bookings/{id:guid}", (Guid id, HttpContext ctx, IHttpClientFactory f) => ProxyAsync(ctx, f, HttpMethod.Get, $"bookings/{id}"));
app.MapGet("/api/users/{userId}/bookings", (string userId, HttpContext ctx, IHttpClientFactory f) => ProxyAsync(ctx, f, HttpMethod.Get, $"users/{Uri.EscapeDataString(userId)}/bookings"));

app.Run();
