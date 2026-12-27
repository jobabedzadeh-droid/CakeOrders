using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace CakeOrders.Web.TagHelpers;

[HtmlTargetElement("icon", Attributes = "name")]
public sealed class WorkspaceIconTagHelper(IUrlHelperFactory urlHelperFactory) : TagHelper
{
    public string Name { get; set; } = string.Empty;
    public string? Size { get; set; }

    [HtmlAttributeNotBound, ViewContext]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "svg";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.SetAttribute("class", Size is "xs" or "sm" or "lg" ? $"workspace-icon workspace-icon--{Size}" : "workspace-icon");
        output.Attributes.SetAttribute("viewBox", "0 0 24 24");
        output.Attributes.SetAttribute("aria-hidden", "true");
        output.Attributes.SetAttribute("focusable", "false");

        var use = new TagBuilder("use");
        var sprite = urlHelperFactory.GetUrlHelper(ViewContext).Content("~/images/workspace-icons.svg");
        use.Attributes["href"] = $"{sprite}#{Name}";
        output.Content.SetHtmlContent(use);
    }
}
