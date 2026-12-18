using Microsoft.OpenApi;
using System.Text.Json.Nodes;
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
        if (operation.RequestBody?.Content?.TryGetValue("application/json", out var media) == true)
        {
            ((OpenApiMediaType)media).Example = path == "orders"
                ? JsonNode.Parse("""{"customerEmail":"demo@example.test","total":39.80,"items":[{"sku":"COFFEE","quantity":2,"unitPrice":19.90}]}""")
                : JsonNode.Parse("""{"eventId":"a1111111-1111-4111-8111-111111111111","orderId":"b2222222-2222-4222-8222-222222222222","type":"payment.approved","sequence":2}""");
        }
        foreach (var response in operation.Responses!)
            response.Value.Description = response.Key switch
            {
                "201" => "Pedido criado. Location contém a URL de consulta. Cobrança assíncrona.",
                "200" => "Consulta bem-sucedida ou repetição do mesmo pedido.",
                "204" => "Evento confirmado, repetido ou ignorado por preservar um estado terminal.",
                "400" => "Entrada inválida. Verifique campos, limites e total dos itens.",
                "401" => "Assinatura HMAC ausente ou inválida.",
                "404" => "Pedido desconhecido.",
                "409" => "Chave de idempotência ou identidade do evento reutilizada com outro conteúdo.",
                "503" => "Confirmações concorrentes. Reenvie o mesmo evento.",
                _ => response.Value.Description
            };
        if (path == "webhooks/payments")
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "X-Payment-Signature", In = ParameterLocation.Header, Required = true,
                Description = "HMAC-SHA256 hexadecimal de 64 caracteres sobre o corpo original.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });
    }
}

