using Ecosystem.WalletService.Api.Middlewares;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Text;

namespace Ecosystem.WalletService.Api.Controllers;

public class BaseController : ControllerBase
{
    protected static object Success(object data)
        => new { Success = true, Code = (int)HttpStatusCode.OK, Data = data };

    protected static object Fail(string message)
        => new { Success = false, Code = (int)HttpStatusCode.BadRequest, Message = message };

    /// <summary>
    /// Re-reads the body that form binding already consumed. The provider signs the bytes exactly
    /// as sent, so the digest cannot be checked against a re-serialised form collection.
    /// <see cref="IpnBufferingMiddleware"/> is what makes the stream rewindable here.
    /// </summary>
    protected async Task<string> ReadRawBody()
    {
        if (!Request.Body.CanSeek)
            return string.Empty;

        Request.Body.Seek(0, SeekOrigin.Begin);

        using var reader = new StreamReader(Request.Body, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }
}
