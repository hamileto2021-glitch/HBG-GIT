using CSM.Application.Common.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api;

public static class ManagementExceptionHttp
{
    public static ActionResult ToActionResult(
        ControllerBase controller,
        ManagementException exception)
    {
        var statusCode = exception.ErrorType switch
        {
            ManagementErrorType.Validation => StatusCodes.Status400BadRequest,
            ManagementErrorType.NotFound => StatusCodes.Status404NotFound,
            ManagementErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ManagementErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };

        return controller.StatusCode(
            statusCode,
            new { message = exception.Message });
    }
}
