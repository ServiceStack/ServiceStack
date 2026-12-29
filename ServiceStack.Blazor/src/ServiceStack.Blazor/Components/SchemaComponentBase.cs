using System.Text.Json;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace ServiceStack.Blazor.Components;

/// <summary>
/// The Base class for components generated from the schema of an API or Data Model, which don't need the App's metadata
/// </summary>
public abstract class SchemaComponentBase : AuthBlazorComponentBase
{
    /// <summary>
    /// The user's timezone, which is only known after the component is interactive
    /// </summary>
    protected TimeZoneInfo TimeZone { get; private set; } = TimeZoneInfo.Utc;

    /// <summary>
    /// Get the schemas of a Data Model and its AutoQuery APIs that the current user can access
    /// </summary>
    protected async Task<ApiResult<AutoSchema>> LoadAutoSchemaAsync(string name)
    {
        var api = await ApiAsync(new AutoQuerySchema { Name = name });
        return ParseSchema(api, AutoSchema.Parse);
    }

    /// <summary>
    /// Get the schema of an API
    /// </summary>
    protected async Task<ApiResult<ApiSchema>> LoadApiSchemaAsync(string name)
    {
        var api = await ApiAsync(new MetadataSchema { Name = name });
        return ParseSchema(api, ApiSchema.Parse);
    }

    static ApiResult<T> ParseSchema<T>(ApiResult<string> api, Func<string, T> parse)
    {
        if (api.Error != null)
            return ApiResult.CreateError<T>(api.Error);
        try
        {
            return ApiResult.Create(parse(api.Response!));
        }
        catch (Exception e)
        {
            return ApiResult.CreateError<T>(e);
        }
    }

    /// <summary>
    /// Load the user's timezone from their browser. Returns true if it changed
    /// </summary>
    protected async Task<bool> LoadTimeZoneAsync()
    {
        try
        {
            await using var format = await JS.InvokeAsync<IJSObjectReference>("Intl.DateTimeFormat");
            var options = await format.InvokeAsync<JsonElement>("resolvedOptions");
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.GetProperty("timeZone").GetString()!);
            var changed = !timeZone.Equals(TimeZone);
            TimeZone = timeZone;
            return changed;
        }
        catch (Exception e)
        {
            // Dates are shown and saved in UTC instead
            BlazorUtils.LogError(e, "Could not get the user's timezone: {0}", e.Message);
            return false;
        }
    }

    /// <summary>
    /// Call an API when its Response Type is only known at runtime
    /// </summary>
    protected async Task<ApiResult<object>> SendAsync(object requestDto, SchemaRequest request, Dictionary<string, InputFileChangeEventArgs>? files = null)
    {
        var responseType = requestDto.GetType().GetTypeWithGenericInterfaceOf(typeof(IReturn<>))?.GetGenericArguments()[0] ?? typeof(EmptyResponse);
        var task = (Task)sendTyped.MakeGenericMethod(responseType).Invoke(this, new object?[] { requestDto, request, files })!;
        await task;
        var api = task.GetType().GetProperty(nameof(Task<object>.Result))!.GetValue(task)!;
        if (((IHasErrorStatus)api).Error is { } error)
            return ApiResult.CreateError<object>(error);
        return ApiResult.Create(api.GetType().GetProperty(nameof(ApiResult<object>.Response))!.GetValue(api) ?? new EmptyResponse());
    }

    static readonly System.Reflection.MethodInfo sendTyped = typeof(SchemaComponentBase)
        .GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
        .First(x => x.Name == nameof(SendAsync) && x.IsGenericMethodDefinition && x.GetParameters().Length == 3);

    /// <summary>
    /// Call an API with the values and files entered in a form
    /// </summary>
    protected async Task<ApiResult<TResponse>> SendAsync<TResponse>(object requestDto, SchemaRequest request,
        Dictionary<string, InputFileChangeEventArgs>? files = null)
    {
        try
        {
            var inProcess = UseGateway && Gateway is IServiceGatewayFormAsync;
            if (request.Reset.Count == 0 && !(files?.Count > 0))
            {
                if (requestDto is IReturnVoid returnVoid)
                {
                    var voidApi = await ApiAsync(returnVoid);
                    return voidApi.Error != null ? ApiResult.CreateError<TResponse>(voidApi.Error) : new ApiResult<TResponse>();
                }
                return (ApiResult<TResponse>)await ApiAsync<TResponse>(requestDto);
            }

            using var formData = new MultipartFormDataContent();
            // In process requests already have the values in the Request DTO
            if (!inProcess)
            {
                foreach (var (name, value) in requestDto.ToObjectDictionary())
                {
                    if (value != null && request.Body.ContainsKey(name))
                        formData.AddParam(name, value);
                }
            }
            if (request.Reset.Count > 0)
                formData.AddParam("reset", string.Join(',', request.Reset));
            foreach (var (name, args) in files ?? new())
            {
                foreach (var file in args.GetMultipleFiles(AutoFormBase<object>.DefaultMaxAllowedFiles))
                    formData.AddBrowserFile(name, file, AutoFormBase<object>.DefaultMaxFileSize);
            }
            return await ApiFormAsync<TResponse>(requestDto, formData);
        }
        catch (Exception e)
        {
            return ApiResult.CreateError<TResponse>(e);
        }
    }

    /// <summary>
    /// The errors that no field in the form will show
    /// </summary>
    protected static string[] FieldsWithErrors(ApiSchema schema, ResponseStatus? status) => status?.Errors?
        .Where(e => schema.Properties.Any(x => !x.IsHidden && e.FieldName?.StartsWith(x.Name, StringComparison.OrdinalIgnoreCase) == true))
        .Select(x => x.FieldName).ToArray() ?? Array.Empty<string>();
}
