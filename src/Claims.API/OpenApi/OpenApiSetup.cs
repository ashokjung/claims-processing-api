using System.Text.Json.Nodes;
using Claims.API.Contracts.V1;
using Claims.API.Endpoints;
using Claims.API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

namespace Claims.API.OpenApi;

/// <summary>Adds what cannot be inferred from the code: the bearer scheme, command headers and body examples.</summary>
public static class OpenApiSetup
{
    private const string Bearer = "Bearer";

    private static readonly Dictionary<Type, string> Examples = new()
    {
        [typeof(RegisterClaimRequest)] = """
            {
              "branchCode": "LDN01", "type": "CardDispute", "segment": "Consumer",
              "claimant": { "customerId": "CUST-1001", "fullName": "Asha Example", "email": "asha@example.com", "accountNumber": "GB00EXMP00000012345678" },
              "transaction": { "reference": "TXN-88213", "amount": 250.00, "postedOn": "2026-12-01" },
              "claimedAmount": { "amount": 250.00, "currency": "GBP" },
              "description": "Goods never arrived and the merchant does not reply."
            }
            """,
        [typeof(AttachEvidenceRequest)] = """
            { "fileName": "receipt.pdf", "contentType": "application/pdf", "sizeBytes": 48213,
              "sha256": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", "storageKey": "evidence/2026/12/receipt.pdf" }
            """,
        [typeof(StartInvestigationRequest)] = """{ "investigatorId": null }""",
        [typeof(CompleteInvestigationRequest)] = """{ "findings": "The merchant could not prove delivery.", "recommendation": "Approve" }""",
        [typeof(ApproveClaimRequest)] = """{ "approvedAmount": { "amount": 250.00, "currency": "GBP" }, "reason": "Evidence supports the claim." }""",
        [typeof(RejectClaimRequest)] = """{ "reason": "The merchant proved delivery to the registered address." }""",
        [typeof(DisputeClaimRequest)] = """{ "reason": "The customer says the signature is not theirs." }""",
        [typeof(RecordRecoveryRequest)] = """{ "amount": { "amount": 100.00, "currency": "GBP" }, "source": "Merchant", "reference": "CHB-5512" }""",
    };

    public static IServiceCollection AddClaimsOpenApi(this IServiceCollection services, bool authDisabled) => services.AddOpenApi("v1", options =>
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo { Title = "Claims Processing API", Version = "v1", Description = "Claim intake, investigation, adjudication, settlement and recovery." };
            if (authDisabled)
            {
                return Task.CompletedTask;
            }

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[Bearer] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" };
            return Task.CompletedTask;
        });

        options.AddOperationTransformer((operation, context, _) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            if (authDisabled)
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(Header(NoAuthenticationHandler.UserHeader, required: false, $"Who is calling. Defaults to {NoAuthenticationHandler.DefaultUser}. Use different names to register, investigate, approve and settle."));
            }
            else if (metadata.OfType<IAuthorizeData>().Any())
            {
                operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Bearer, context.Document)] = [] }];
            }

            if (metadata.OfType<IdempotentCommandMetadata>().Any())
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(Header(IdempotencyFilter.HeaderName, required: true, "Unique per logical request. Reuse the same value when you retry."));
                operation.Parameters.Add(Header("If-Match", required: false, "The ETag you last read. The command fails with 412 if the claim has changed."));
            }

            var bodyType = context.Description.ParameterDescriptions.Select(p => p.Type).FirstOrDefault(t => t is not null && Examples.ContainsKey(t));
            if (bodyType is not null && operation.RequestBody?.Content is { } content)
            {
                foreach (var media in content.Values.OfType<OpenApiMediaType>())
                {
                    media.Example = JsonNode.Parse(Examples[bodyType]);
                }
            }

            return Task.CompletedTask;
        });
    });

    private static OpenApiParameter Header(string name, bool required, string description) => new()
    {
        Name = name,
        In = ParameterLocation.Header,
        Required = required,
        Description = description,
        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
    };
}
