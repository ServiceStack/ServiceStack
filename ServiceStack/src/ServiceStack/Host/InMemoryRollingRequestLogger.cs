using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ServiceStack.Auth;
using ServiceStack.Web;

namespace ServiceStack.Host;

public class InMemoryRollingRequestLogger : IRequestLogger
{
    internal static long requestId = 0;

    public const int DefaultCapacity = 1000;
    protected readonly ConcurrentQueue<RequestLogEntry> logEntries = new();
    protected readonly int capacity;

    public bool EnableSessionTracking { get; set; }

    public bool EnableRequestBodyTracking { get; set; }
    public Func<IRequest, bool> RequestBodyTrackingFilter { get; set; }

    public bool EnableResponseTracking { get; set; }
    public Func<IRequest, bool> ResponseTrackingFilter { get; set; }

    public bool EnableErrorTracking { get; set; }

    public bool LimitToServiceRequests { get; set; }

    public Func<IRequest, bool> SkipLogging { get; set; }
        
    public Type[] ExcludeRequestDtoTypes { get; set; }

    public Type[] HideRequestBodyForRequestDtoTypes { get; set; }
        
    public Type[] ExcludeResponseTypes { get; set; }

    public Action<IRequest, RequestLogEntry> RequestLogFilter { get; set; }

    public Func<object,bool> IgnoreFilter { get; set; } 

    public Func<DateTime> CurrentDateFn { get; set; } = () => DateTime.UtcNow;

    protected InMemoryRollingRequestLogger() {}

    public InMemoryRollingRequestLogger(int? capacity = DefaultCapacity)
    {
        this.capacity = capacity.GetValueOrDefault(DefaultCapacity);
    }

    public virtual bool ShouldSkip(IRequest req, object requestDto)
    {
        var dto = requestDto ?? req?.Dto;
        if (LimitToServiceRequests && dto == null)
            return true;

        var requestType = dto?.GetType();

        return ExcludeRequestType(requestType) || (req != null && SkipLogging?.Invoke(req) == true);
    }

    public virtual void Log(IRequest request, object requestDto, object response, TimeSpan requestDuration)
    {
        if (request == null)
            return;

        if (ShouldSkip(request, requestDto))
            return;

        var requestType = requestDto?.GetType();

        var entry = CreateEntry(request, requestDto, response, requestDuration, requestType);

        RequestLogFilter?.Invoke(request, entry);

        if (IgnoreFilter != null)
        {
            if (entry.RequestDto != null && IgnoreFilter(entry.RequestDto))
                entry.RequestDto = null;
            if (entry.ResponseDto != null && IgnoreFilter(entry.ResponseDto))
                entry.ResponseDto = null;
            if (entry.Session != null && IgnoreFilter(entry.Session))
                entry.Session = null;
            if (entry.ErrorResponse != null && IgnoreFilter(entry.ErrorResponse))
                entry.ErrorResponse = null;
            if (entry.ExceptionData != null)
            {
                List<object> keysToRemove = null;
                foreach (var key in entry.ExceptionData.Keys)
                {
                    if (key == null) continue;
                    var val = entry.ExceptionData[key];
                    if (val != null && IgnoreFilter(val))
                    {
                        keysToRemove ??= [];
                        keysToRemove.Add(key);
                    }
                }
                keysToRemove?.Each(entry.ExceptionData.Remove);
            }
        }

        logEntries.Enqueue(entry);

        while (capacity > 0 && logEntries.Count > capacity)
            logEntries.TryDequeue(out _);
    }

    private static string GetRequestBody(IRequest request)
    {
        try
        {
            return request.GetRawBody();
        }
        catch (RequestBodyTooLargeException e)
        {
            return e.Message; // still log Requests rejected for exceeding MaxDecompressedRequestBodySize
        }
    }

    protected RequestLogEntry CreateEntry(IRequest request, object requestDto, object response, TimeSpan requestDuration, Type requestType)
    {
        var entry = new RequestLogEntry
        {
            Id = Interlocked.Increment(ref requestId),
            TraceId = request.GetTraceId(),
            OperationName = request.OperationName,
            DateTime = CurrentDateFn(),
            RequestDuration = requestDuration,
            HttpMethod = request.Verb,
            AbsoluteUri = request.AbsoluteUri,
            PathInfo = request.PathInfo,
            IpAddress = request.UserHostAddress,
            ForwardedFor = request.Headers?[HttpHeaders.XForwardedFor],
            Referer = request.Headers?[HttpHeaders.Referer],
            Headers = request.Headers?.ToDictionary() ?? new(),
            UserAuthId = request.GetItemStringValue(HttpHeaders.XUserAuthId),
            Items = SerializableItems(request.Items),
            Session = EnableSessionTracking ? request.GetSession() : null,
            StatusCode = request.Response?.StatusCode ?? 0,
            StatusDescription = request.Response?.StatusDescription
        };

        if (request.Response is IHasHeaders hasHeaders)
            entry.ResponseHeaders = hasHeaders.Headers;

        var isClosed = request.Response?.IsClosed == true;
        if (!isClosed)
        {
            entry.UserAuthId = request.GetItemOrCookie(HttpHeaders.XUserAuthId);
            entry.SessionId = HostContext.AppHost != null ? request.GetSessionId() : null;
        }

        if (string.IsNullOrEmpty(entry.UserAuthId))
        {
            if (request.Items != null
                && request.Items.TryGetValue(Keywords.Session, out var oSession) 
                && oSession is IAuthSession { UserAuthId: not null } authSession)
            {
                entry.UserAuthId = authSession.UserAuthId;
                entry.Meta ??= new();
                entry.Meta["username"] = authSession.UserAuthName ?? authSession.UserName;
            }
        }
        var apiKey = request.GetApiKey();
        if (apiKey != null)
        {
            if (string.IsNullOrEmpty(entry.UserAuthId))
            {
                entry.UserAuthId = apiKey.UserAuthId;
            }

            entry.Meta ??= new();
            entry.Meta["apikey"] = apiKey.Key;
            var apiKeyNameFn = TypeProperties.Get(apiKey.GetType()).GetPublicGetter("Name");
            if (apiKeyNameFn != null)
            {
                entry.Meta["keyname"] = apiKeyNameFn(apiKey)?.ToString();
            }
        }
        else
        {
            var bearerToken = request.GetBearerToken();
            if (!string.IsNullOrEmpty(bearerToken))
            {
                entry.Meta ??= new();
                entry.Meta["bearer"] = bearerToken;
            }
        }

        if (HideRequestBodyForRequestDtoTypes != null
            && requestType != null
            && !HideRequestBodyForRequestDtoTypes.Any(x => x != null && x.IsAssignableFrom(requestType)))
        {
            entry.RequestDto = requestDto;

            if (!isClosed)
                entry.FormData = request.FormData?.ToDictionary();

            var enableRequestBodyTracking = RequestBodyTrackingFilter?.Invoke(request);
            if (enableRequestBodyTracking ?? EnableRequestBodyTracking && request.CanReadRequestBody())
            {
#if NETCORE
                    // https://forums.servicestack.net/t/unexpected-end-of-stream-when-uploading-to-aspnet-core/6478/6
                    if (!request.ContentType.MatchesContentType(MimeTypes.MultiPartFormData))
                    {
                        entry.RequestBody = GetRequestBody(request);
                    }
#else
                entry.RequestBody = GetRequestBody(request);
#endif
            }
        }

        // Error Response has been converted into Response DTO before it's logged at end of request, use Result to get original error
        var useResponse = (request.Response?.Items != null && request.Response.Items.TryGetValue(Keywords.Result, out var originalResponse) == true
            ? originalResponse
            : null) ?? response;

        if (!useResponse.IsErrorResponse() && (request.Response?.StatusCode ?? 200) < 400)
        {
            var enableResponseTracking = ResponseTrackingFilter?.Invoke(request);
            if (enableResponseTracking ?? EnableResponseTracking)
            {
                var responseDto = response.GetResponseDto();
                if (responseDto != null && (ExcludeResponseTypes == null || !ExcludeResponseTypes.Any(x => x != null && x.IsInstanceOfType(responseDto))))
                {
                    entry.ResponseDto = responseDto;
                }
            }
        }
        else
        {
            if (EnableErrorTracking)
            {
                entry.ErrorResponse = response;

                if (useResponse is IHttpError httpError)
                {
                    entry.StatusCode = (int)httpError.StatusCode;
                    entry.StatusDescription = httpError.StatusDescription;
                }
                if (useResponse is Exception exception)
                {
                    if (exception.InnerException != null)
                        exception = exception.InnerException;
                        
                    entry.ExceptionSource = exception.Source;
                    entry.ExceptionData = exception.Data;
                }
            }
        }

        return entry;
    }

    protected bool ExcludeRequestType(Type requestType)
    {
        return ExcludeRequestDtoTypes != null
               && requestType != null
               && ExcludeRequestDtoTypes.Any(x => x != null && x.IsAssignableFrom(requestType));
    }

    public Dictionary<string, string> SerializableItems(Dictionary<string, object> items)
    {
        var to = new Dictionary<string, string>();
        if (items == null) return to;

        foreach (var item in items)
        {
            var value = item.Value?.ToString() ?? "(null)";
            to[item.Key] = value;
        }

        return to;
    }

    public virtual List<RequestLogEntry> GetLatestLogs(int? take)
    {
        return take.HasValue
            ? [..logEntries.Take(Math.Max(0, take.Value))]
            : [..logEntries];
    }

    public static object ToSerializableErrorResponse(object response)
    {
        if (response == null) return null;
        if (response is IHttpResult errorResult)
            return errorResult.Response;
        if (response is ErrorResponse errorResponse)
            return errorResponse.GetResponseDto();

        var ex = response as Exception;
        return ex?.ToResponseStatus();
    }
}
