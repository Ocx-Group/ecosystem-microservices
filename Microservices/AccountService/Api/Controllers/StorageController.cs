using Asp.Versioning;
using Ecosystem.AccountService.Api.Models;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.Infra.IoC.Storage;
using Microsoft.AspNetCore.Mvc;

namespace Ecosystem.AccountService.Api.Controllers;

[ApiController]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/[controller]")]
public class StorageController : BaseController
{
    private readonly IObjectStorageService _storage;
    private readonly IUploadFolderPolicy _folderPolicy;

    public StorageController(IObjectStorageService storage, IUploadFolderPolicy folderPolicy)
    {
        _storage = storage;
        _folderPolicy = folderPolicy;
    }

    [HttpPost("upload")]
    [RequestSizeLimit(10_485_760)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Upload(
        [FromForm] UploadFileRequest request,
        CancellationToken ct)
    {
        var session = Request.Headers["X-Session-Token"].ToString();
        if (!await _folderPolicy.CanWriteAsync(session, request.Folder))
            return Ok(Fail("The upload folder is not allowed."));

        try
        {
            return Ok(Success(await _storage.UploadAsync(request.File, request.Folder, request.FileName, ct)));
        }
        catch (ArgumentException e)
        {
            return Ok(Fail(e.Message));
        }
    }
}
