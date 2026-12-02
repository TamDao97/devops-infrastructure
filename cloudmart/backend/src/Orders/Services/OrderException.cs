namespace CloudMart.Orders.Services;

public sealed class OrderException(int statusCode, string title, string detail) : Exception(detail)
{
    public int StatusCode { get; } = statusCode;
    public string Title { get; } = title;
}
