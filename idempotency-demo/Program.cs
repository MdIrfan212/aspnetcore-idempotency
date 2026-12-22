var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.UseMiddleware<IdempotencyMiddleware>();

app.MapPost("/orders", async (Order order) =>
{
    await Task.Delay(500); // pretend to charge a card
    var id = Guid.NewGuid();
    return Results.Created($"/orders/{id}", new { id, order.Item, order.Quantity });
});

app.Run();

record Order(string Item, int Quantity);
