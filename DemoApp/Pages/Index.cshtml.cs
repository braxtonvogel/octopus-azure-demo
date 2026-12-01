using System.ComponentModel.DataAnnotations;
using System.Globalization;
using DemoApp.Data;
using DemoApp.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OpenFeature;

namespace DemoApp.Pages;

// Kestrel enforces RequestSizeLimit when the body is read. TestServer may not, and a real
// 413 can turn into a 500 behind UseExceptionHandler. So MaxContentLength rejects a too-large
// Content-Length with 413 first. Order 800 runs before the size filter (900) and antiforgery (1000).
[RequestSizeLimit(16384)]
[MaxContentLength(16384)]
public class IndexModel(AppDbContext db, IFeatureClient flags, IConfiguration config, INoteWriter noteWriter) : PageModel
{
    private const int MaxPage = 1000;

    public List<Note> Notes { get; set; } = [];
    public int CurrentPage { get; private set; } = 1;
    public bool HasMore { get; private set; }
    // Octopus feature flag "note-character-counter": shows "n / 500" under the note box. Default off.
    public bool ShowCharacterCounter { get; set; }
    [BindProperty]
    [StringLength(500)]
    public string NewText { get; set; } = "";

    public async Task OnGetAsync([FromQuery(Name = "p")] string? p)
    {
        await LoadPageAsync(ParsePage(p));
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            await LoadPageAsync(1);
            return Page();
        }

        if (!string.IsNullOrWhiteSpace(NewText))
        {
            // Saves the note; with Service Bus configured it also records NoteCreated in the outbox.
            await noteWriter.SaveAsync(NewText.Trim());
        }
        return RedirectToPage();
    }

    // Missing, non-numeric or overflowing values mean page 1. Others are clamped to 1..MaxPage.
    private static int ParsePage(string? p)
    {
        if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            return 1;
        }
        return Math.Clamp(n, 1, MaxPage);
    }

    private int PageSize()
    {
        var size = int.TryParse(config["Notes:PageSize"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 50;
        return Math.Clamp(size, 1, 200);
    }

    private async Task LoadPageAsync(int page)
    {
        ShowCharacterCounter = await flags.GetBooleanValueAsync("note-character-counter", false);
        var size = PageSize();
        var skip = (page - 1) * size; // page is already clamped, so this can't overflow
        // One extra row tells us if there is an older page. No COUNT query.
        var rows = await db.Notes
            .OrderByDescending(n => n.CreatedUtc)
            .ThenByDescending(n => n.Id)
            .Skip(skip)
            .Take(size + 1)
            .ToListAsync();
        HasMore = rows.Count > size;
        if (HasMore)
        {
            rows.RemoveRange(size, rows.Count - size);
        }
        Notes = rows;
        CurrentPage = page;
    }
}

// Answers 413 when the declared body size is over the limit, before the body is read.
[AttributeUsage(AttributeTargets.Class)]
public sealed class MaxContentLengthAttribute(long maxBytes) : Attribute, IAuthorizationFilter, IOrderedFilter
{
    public int Order => 800;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (context.HttpContext.Request.ContentLength > maxBytes)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
        }
    }
}
