using Blackbird.Applications.Sdk.Common;

namespace Apps.AEM.Models.Responses;

public class ContentPathResponse(string contentId)
{
    [Display("Content path")]
    public string ContentId { get; set; } = contentId;
}
