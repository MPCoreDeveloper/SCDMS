using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Pages;

/// <summary>
/// New studio shell. It deliberately keeps page-model work limited to session/bootstrap data;
/// interactive query execution is handled by the asynchronous JSON API.
/// </summary>
public sealed class StudioModel(
    ViewerSessionServices sessionServices,
    IMetadataService metadataService) : PageModel
{
    public ViewerSessionState? ActiveSession { get; private set; }

    public IReadOnlyList<string> Tables { get; private set; } = [];

    public string? LoadError { get; private set; }

    public string? TargetKey { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        ActiveSession = sessionServices.ConnectionService.GetCurrentSession();
        if (ActiveSession is null)
        {
            return RedirectToPage("/Index", new { returnUrl = Url.Page("/Studio") });
        }

        TargetKey = ConnectionTargetKey.Build(ActiveSession);

        try
        {
            Tables = await metadataService.GetTableNamesAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LoadError = exception.Message;
        }

        return Page();
    }
}
