namespace Audexa.Backend.Services.ApiGateway;

public sealed class ApiGatewayException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
