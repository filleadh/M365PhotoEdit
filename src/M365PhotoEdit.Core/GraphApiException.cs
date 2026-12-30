using System.Net;

namespace M365PhotoEdit.Core;

public class GraphApiException : Exception
{
    public HttpStatusCode StatusCode { get; }
    public string? Code { get; }
    public string? RequestId { get; }

    public GraphApiException(HttpStatusCode statusCode, string? code, string? requestId, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
        RequestId = requestId;
    }
}
