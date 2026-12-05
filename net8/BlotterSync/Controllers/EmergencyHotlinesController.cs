using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlotterSync.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/emergency-hotlines")]
public sealed class EmergencyHotlinesController : ControllerBase
{
    // Allow canonical international numbers and short service codes, with no dial-string modifiers.
    private static readonly Regex DialableNumber = new(@"\A(?:\+[1-9][0-9]{6,14}|[0-9]{3,6})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly HotlineContact[] DemoContacts =
    [
        Contact("Demo fire service", "Fire", "Demo availability: 24 hours", "+12025550103", 30),
        Contact("Demo barangay desk", "Barangay", "Demo availability: weekdays", "+12025550101", 10),
        Contact("Demo medical response", "Medical", "Demo availability: 24 hours", "+12025550104", 40),
        Contact("Demo safety desk", "Police", "Demo availability: 24 hours", "+12025550102", 20)
    ];

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<HotlineDirectoryDTO> Get([FromServices] IConfiguration configuration,
        [FromServices] IWebHostEnvironment environment, [FromServices] ILogger<EmergencyHotlinesController> logger)
    {
        var demo = environment.IsDevelopment() && configuration.GetValue<bool>("Demo:Enabled");
        IEnumerable<HotlineContact> contacts = demo ? DemoContacts : ApprovedContacts(configuration, logger);
        return Ok(new HotlineDirectoryDTO(demo, contacts
            .OrderBy(contact => contact.SortOrder)
            .ThenBy(contact => contact.Entry.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(contact => contact.Entry.Agency, StringComparer.OrdinalIgnoreCase)
            .ThenBy(contact => contact.Entry.PhoneNumber, StringComparer.Ordinal)
            .Select(contact => contact.Entry)
            .ToArray()));
    }

    private static IEnumerable<HotlineContact> ApprovedContacts(IConfiguration configuration,
        ILogger<EmergencyHotlinesController> logger)
    {
        foreach (var entry in configuration.GetSection("EmergencyHotlines:Contacts").GetChildren())
        {
            if (!bool.TryParse(entry["Approved"], out var approved) || !approved) continue;

            var agency = entry["Agency"]?.Trim();
            var category = entry["Category"]?.Trim();
            var availability = entry["Availability"]?.Trim();
            var phoneNumber = entry["PhoneNumber"]?.Trim();
            if (agency is not { Length: > 0 and <= 120 } || category is not { Length: > 0 and <= 50 } ||
                availability is not { Length: > 0 and <= 160 } || phoneNumber == null ||
                !DialableNumber.IsMatch(phoneNumber))
            {
                logger.LogWarning("Omitting emergency hotline configuration entry {EntryKey} because its public fields are invalid.", entry.Key);
                continue;
            }

            var sortOrder = int.TryParse(entry["SortOrder"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var order)
                ? order : 0;
            var sourceUrl = Uri.TryCreate(entry["SourceUrl"], UriKind.Absolute, out var source)
                && source.Scheme == Uri.UriSchemeHttps ? source.AbsoluteUri : null;
            yield return Contact(agency, category, availability, phoneNumber, sortOrder, sourceUrl);
        }
    }

    private static HotlineContact Contact(string agency, string category, string availability, string phoneNumber, int sortOrder, string? sourceUrl = null) =>
        new(sortOrder, new HotlineEntryDTO(agency, category, availability, phoneNumber, $"tel:{phoneNumber}", sourceUrl));

    private sealed record HotlineContact(int SortOrder, HotlineEntryDTO Entry);
}

public sealed record HotlineDirectoryDTO(bool Demo, IReadOnlyList<HotlineEntryDTO> Contacts);
public sealed record HotlineEntryDTO(string Agency, string Category, string Availability, string PhoneNumber, string DialUrl, string? SourceUrl = null);
