using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Storage;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.OpenApi;

namespace Beacon.Api;

/// <summary>URL versions of the integration API. <c>/api</c> serves the latest version.</summary>
internal static class ApiVersion
{
    internal const int Latest = 1;

    /// <summary>OpenAPI document names, one per version: <c>/openapi/v1.json</c>, <c>/openapi/v2.json</c>.</summary>
    internal static IEnumerable<string> Documents => Enumerable.Range(1, Latest).Select(v => $"v{v}");

    /// <summary>Maps the routes of <paramref name="map"/> under <c>/api/v{n}</c> per version and under <c>/api</c> for the latest version.</summary>
    internal static void MapVersioned(this IEndpointRouteBuilder routes, Action<RouteGroupBuilder, int> map)
    {
        for (var version = 1; version <= Latest; version++)
            map(routes.MapGroup($"/api/v{version}").WithGroupName($"v{version}"), version);
        map(routes.MapGroup("/api").ExcludeFromDescription(), Latest);
    }

    // Route names must be unique across versions; the operation id must stay stable for generated clients.
    internal static TBuilder WithOperationId<TBuilder>(this TBuilder builder, string operationId) where TBuilder : IEndpointConventionBuilder =>
        builder.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.OperationId = operationId;
            return Task.CompletedTask;
        });

    // Optional parameters have no default to prefill: API clients prefill the example.
    internal static TBuilder WithParameterExample<TBuilder>(this TBuilder builder, string name, JsonNode example) where TBuilder : IEndpointConventionBuilder =>
        builder.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            if (operation.Parameters?.FirstOrDefault(p => p.Name == name) is OpenApiParameter parameter)
                parameter.Example = example;
            return Task.CompletedTask;
        });

    // A top-level array body has no property to carry [Length]: set the item limits on the request schema.
    internal static TBuilder WithArrayBodyLimit<TBuilder>(this TBuilder builder, int maxItems) where TBuilder : IEndpointConventionBuilder =>
        builder.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            if (operation.RequestBody?.Content is { } content)
            {
                foreach (var media in content.Values)
                {
                    if (media.Schema is OpenApiSchema schema)
                    {
                        schema.MinItems = 1;
                        schema.MaxItems = maxItems;
                    }
                }
            }
            return Task.CompletedTask;
        });
}

/// <summary>OpenAPI 3.2 documents of the integration API.</summary>
internal static class OpenApiSetup
{
    internal static IServiceCollection AddBeaconOpenApi(this IServiceCollection services)
    {
        foreach (var name in ApiVersion.Documents)
        {
            services.AddOpenApi(name, options =>
            {
                options.AddDocumentTransformer(DescribeDocument);
                options.AddOperationTransformer(DescribeOperationAsync);
                options.AddSchemaTransformer(DescribeSchema);
            });
        }
        return services;
    }

    private static async Task DescribeDocument(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info.Title = "API Reference";
        document.Info.Version = context.DocumentName;
        document.Info.Contact = new OpenApiContact { Name = "Beacon", Url = new Uri("https://github.com/melosso/beacon") };
        document.Info.License = new OpenApiLicense { Name = "EUPL-1.2", Identifier = "EUPL-1.2" };
        document.Info.Description = "Centralize email consent across every sending platform. Easily check or update granular permissions by category, and give users direct preference links to manage their own subscriptions.";

        // Scalar API Reference has no logo option; it renders the description as markdown.
        var defaultIdentity = context.ApplicationServices.GetService<BrandIdentityService>()?.GetAll().FirstOrDefault(i => i.IsDefault);
        string? logoSrc = null;
        try { logoSrc = defaultIdentity is null ? null : JsonSerializer.Deserialize<Beacon.Core.Models.BrandIdentitySettings>(defaultIdentity.Settings)?.Logo?.Src; }
        catch (JsonException) { logoSrc = null; } // Malformed brand settings: document without a logo.
        if (logoSrc is not null && !logoSrc.Contains('>') &&
            (logoSrc.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || logoSrc.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)))
            document.Info.Description = $"![{document.Info.Title}](<{logoSrc}>)\n\n{document.Info.Description}";

        // Request-derived server URLs are internal hosts on proxied deployments. Publish PublicUrl.
        var publicUrl = context.ApplicationServices.GetService<InstanceOptions>()?.PublicUrl;
        document.Servers = string.IsNullOrEmpty(publicUrl) ? null : [new OpenApiServer { Url = publicUrl, Description = "Public API (Beacon:PublicUrl)" }];

        document.Tags = new HashSet<OpenApiTag>
        {
            new() { Name = "Permission Management", Summary = "Permissions", Description = "Check and set consent per email, and create preference links. Your CRM, ERP or marketing tool mails people who agreed." },
            new() { Name = "Buckets", Summary = "Buckets", Description = "Returns buckets, their permissions and their contacts. Use it to pick a bucket or export consent records." },
            new() { Name = "Submission Forms", Summary = "Submission forms", Description = "Collects submissions from public forms. No API key needed: allowed websites and rate limits block abuse." },
            new() { Name = "Permission Control", Summary = "Preference pages", Description = "Pages where recipients change their own mail preferences, opened from links in your emails." }
        };

        // One API key, two headers: Bearer is the default, X-Api-Key the alternative
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "API key in the Authorization header: `Bearer <api-key>`."
        };
        document.Components.SecuritySchemes["ApiKey"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
            Description = "The same API key in the X-Api-Key header."
        };

        document.AddComponent(nameof(BucketChangedEvent), await context.GetOrCreateSchemaAsync(typeof(BucketChangedEvent), null, cancellationToken));
        document.Webhooks = new Dictionary<string, IOpenApiPathItem>
        {
            ["consentChanged"] = Webhook("ConsentChanged", "Consent changed",
                "Calls your webhook URL when a contact's consent changes to keep external systems in sync. Method, headers, and body are configured per bucket. Failed deliveries are retried after 2, 10, and 30 seconds.",
                new OpenApiRequestBody
                {
                    Description = "Body template of the bucket with variables filled in: `{{bucket}}`, `{{email}}`, `{{emailHash}}`, `{{timestamp}}` (ISO 8601), `{{permissions}}` (JSON array of `{permission, status}`, status `OptedIn`, `OptedOut` or `PendingConfirmation`), `{{customFields}}`.",
                    Content = new Dictionary<string, IOpenApiMediaType>
                    {
                        // Default body template of the admin UI (webhooks.js), rendered.
                        ["application/json"] = new OpenApiMediaType
                        {
                            Schema = new OpenApiSchema(),
                            Example = JsonNode.Parse("""{"bucket":"newsletter","emailHash":"9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08","permissions":[{"permission":"marketing","status":"OptedOut"}],"timestamp":"2026-01-15T09:30:00.0000000Z"}""")
                        }
                    }
                }),
            ["bucketChanged"] = Webhook("BucketChanged", "Bucket changed",
                "Calls your webhook URL when a bucket is archived, unarchived or deleted, or a permission is added or removed. Requires bucket events on the webhook of the bucket. Method and headers are configured per bucket. Failed deliveries are retried after 2, 10, and 30 seconds.",
                new OpenApiRequestBody
                {
                    Description = "Event type and the bucket state after the change. `type`: `bucket.archived`, `bucket.unarchived`, `bucket.deleted`, `bucket.permission_added`, `bucket.permission_removed`. Minor versions can add types: ignore unknown types.",
                    Required = true,
                    Content = new Dictionary<string, IOpenApiMediaType>
                    {
                        ["application/json"] = new OpenApiMediaType
                        {
                            Schema = new OpenApiSchemaReference(nameof(BucketChangedEvent), document),
                            Example = JsonNode.Parse("""{"type":"bucket.permission_added","bucket":"newsletter","permissions":["marketing","product_updates"],"isArchived":false,"timestamp":"2026-01-15T09:30:00.0000000Z","permission":"product_updates"}""")
                        }
                    }
                })
        };

        // Set the host document for references to resolve correctly
        document.SetReferenceHostDocument();
    }

    private static OpenApiPathItem Webhook(string operationId, string summary, string description, OpenApiRequestBody body) => new()
    {
        Operations = new Dictionary<HttpMethod, OpenApiOperation>
        {
            [HttpMethod.Post] = new()
            {
                OperationId = operationId,
                Summary = summary,
                Description = description,
                Parameters =
                [
                    new OpenApiParameter
                    {
                        Name = "X-Beacon-Signature",
                        In = ParameterLocation.Header,
                        Description = "Hex-encoded HMAC-SHA256 signature of the raw request body (`sha256=<hex>`), keyed with the base64-decoded bucket webhook secret. Included only when a secret is configured for the bucket.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^sha256=[0-9a-f]{64}$" }
                    },
                    new OpenApiParameter
                    {
                        Name = "webhook-id",
                        In = ParameterLocation.Header,
                        Required = true,
                        Description = "Unique Standard Webhooks message identifier. Remains identical across retry attempts so you can safely deduplicate events.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^msg_[0-9a-f]{32}$" }
                    },
                    new OpenApiParameter
                    {
                        Name = "webhook-timestamp",
                        In = ParameterLocation.Header,
                        Required = true,
                        Description = "Standard Webhooks delivery timestamp in Unix seconds. Reject requests older than 5 minutes to prevent replay attacks.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" }
                    },
                    new OpenApiParameter
                    {
                        Name = "webhook-signature",
                        In = ParameterLocation.Header,
                        Description = "Standard Webhooks signature formatted as `v1,<base64>`, computed as an HMAC-SHA256 of `{webhook-id}.{webhook-timestamp}.{body}` using the bucket secret prefixed with `whsec_`. Included only when a secret is configured for the bucket.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^v1,[A-Za-z0-9+/=]{44}$" }
                    }
                ],
                RequestBody = body,
                Responses = new OpenApiResponses
                {
                    ["2XX"] = new OpenApiResponse { Description = "Success" }
                }
            }
        }
    };

    private static async Task DescribeOperationAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var hasAuthorization = context.Description.ActionDescriptor.EndpointMetadata
            .Any(m => m is Microsoft.AspNetCore.Authorization.IAuthorizeData);
        if (hasAuthorization)
        {
            // Separate requirements: either scheme authorizes the operation
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement { { new OpenApiSecuritySchemeReference("Bearer"), new List<string>() } });
            operation.Security.Add(new OpenApiSecurityRequirement { { new OpenApiSecuritySchemeReference("ApiKey"), new List<string>() } });
        }

        var error = await ApiErrorSchemaAsync(context, cancellationToken);
        operation.Responses ??= [];
        // The global rate limiter applies to every operation.
        foreach (var code in new[] { "429", "500" })
        {
            if (!operation.Responses.ContainsKey(code))
                operation.Responses[code] = new OpenApiResponse { Content = new Dictionary<string, IOpenApiMediaType> { ["application/json"] = new OpenApiMediaType { Schema = error } } };
        }

        foreach (var (code, response) in operation.Responses)
        {
            if (response is not OpenApiResponse concrete) continue;
            if (code == "303")
                AddHeader(concrete, "Location", "Address of the success or error page.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri" });
            if (code == "429")
                AddHeader(concrete, "Retry-After", "Seconds to wait before the next request.", new OpenApiSchema { Type = JsonSchemaType.Integer });
            if (code.StartsWith('2') || code.StartsWith('4'))
            {
                AddHeader(concrete, "RateLimit-Policy", "Per-client request budget: `\"global\";q=<requests>;w=<seconds>`.", new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = 100 });
                AddHeader(concrete, "RateLimit", "Requests left in the current window: `\"global\";r=<remaining>`.", new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = 100 });
            }
            AddHeader(concrete, "Access-Control-Allow-Origin", "Present if the request `Origin` is an allowed origin (`Beacon:AllowedOrigins`, or the origins of the submission form).", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri", MaxLength = 2048 });
            // Status semantics are standard HTTP; the description lists the error codes of the status.
            if (!int.TryParse(code, out var status)) continue;
            concrete.Description = ReasonPhrases.GetReasonPhrase(status);
            if (concrete.Content?.ContainsKey("application/json") == true && ApiErrorCode.ByStatus.TryGetValue(status, out var codes))
                concrete.Description += $". Error codes: {codes}.";
        }
    }

    private static async Task<IOpenApiSchema> ApiErrorSchemaAsync(OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (context.Document is not { } document)
            return await context.GetOrCreateSchemaAsync(typeof(ApiError), null, cancellationToken);
        if (document.Components?.Schemas?.ContainsKey(nameof(ApiError)) != true)
            document.AddComponent(nameof(ApiError), await context.GetOrCreateSchemaAsync(typeof(ApiError), null, cancellationToken));
        return new OpenApiSchemaReference(nameof(ApiError), document);
    }

    private static void AddHeader(OpenApiResponse response, string name, string description, OpenApiSchema schema)
    {
        response.Headers ??= new Dictionary<string, IOpenApiHeader>();
        response.Headers[name] = new OpenApiHeader { Description = description, Schema = schema };
    }

    private static Task DescribeSchema(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        // Web JSON defaults also read numbers from strings; document the canonical integer.
        if (schema.Type is { } type && type.HasFlag(JsonSchemaType.Integer) && type.HasFlag(JsonSchemaType.String))
        {
            schema.Type = type & ~JsonSchemaType.String;
            schema.Pattern = null;
        }

        // Success is get-only: System.Text.Json rejects [Required] without a setter. ApiError has two constructors: errors is not inferred.
        if (schema.Properties is { } properties && properties.ContainsKey("success"))
        {
            schema.Required ??= new HashSet<string>();
            schema.Required.Add("success");
            if (properties.ContainsKey("errors"))
                schema.Required.Add("errors");
        }

        var attributes = context.JsonPropertyInfo?.AttributeProvider;
        if (attributes?.IsDefined(typeof(EmailAddressAttribute), true) == true)
            schema.Format = "email";

        // [MaxLength] on a dictionary limits its entries. String dictionaries are custom fields.
        if (schema.AdditionalProperties is OpenApiSchema values
            && attributes?.GetCustomAttributes(typeof(MaxLengthAttribute), true) is [MaxLengthAttribute maxEntries, ..])
        {
            schema.MaxProperties = maxEntries.Length;
            if (values.Type?.HasFlag(JsonSchemaType.String) == true)
            {
                values.MaxLength = Beacon.Core.Validation.InputValidator.MaxCustomFieldValueLength;
                schema.PropertyNames = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = Beacon.Core.Validation.InputValidator.MaxCustomFieldKeyLength };
            }
            else
            {
                schema.PropertyNames = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = Beacon.Core.Validation.InputValidator.MaxPermissionLength, Pattern = Beacon.Core.Validation.InputValidator.NamePattern };
            }
        }

        if (schema.Enum is null
            && attributes?.GetCustomAttributes(typeof(AllowedValuesAttribute), true) is [AllowedValuesAttribute allowed, ..])
            schema.Enum = allowed.Values.Select(v => JsonValue.Create(v?.ToString())).OfType<JsonNode>().ToList();

        return Task.CompletedTask;
    }
}
