using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Orders.Api;

public sealed class SwaggerHeaders : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "X-Correlation-ID", In = ParameterLocation.Header,
            Description = "Correlação opcional, até 64 caracteres alfanuméricos, ponto, hífen ou sublinhado.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
        var path = context.ApiDescription.RelativePath;
        if (path == "orders" && context.ApiDescription.HttpMethod == "POST")
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Idempotency-Key", In = ParameterLocation.Header, Required = true,
                Description = "Chave única da compra, com até 128 caracteres ASCII visíveis. Reutilize somente para repetir o mesmo conteúdo.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });
        if (path == "webhooks/payments")
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "X-Payment-Signature", In = ParameterLocation.Header, Required = true,
                Description = "HMAC-SHA256 hexadecimal de 64 caracteres sobre o corpo original.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });
    }
}
