using DasBlog.Services;
using DasBlog.Web.Settings;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace DasBlog.Web.TagHelpers.Site
{
	[HtmlTargetElement("theme-stylesheets", TagStructure = TagStructure.WithoutEndTag)]
	public class ThemeStylesheetsTagHelper : TagHelper
	{
		private readonly IDasBlogSettings dasBlogSettings;
		private readonly IUrlHelperFactory urlHelperFactory;

		public ThemeStylesheetsTagHelper(IDasBlogSettings dasBlogSettings, IUrlHelperFactory urlHelperFactory)
		{
			this.dasBlogSettings = dasBlogSettings;
			this.urlHelperFactory = urlHelperFactory;
		}

		[ViewContext]
		public ViewContext ViewContext { get; set; }

		public override void Process(TagHelperContext context, TagHelperOutput output)
		{
			output.TagName = null;
			output.TagMode = TagMode.StartTagAndEndTag;

			var urlHelper = urlHelperFactory.GetUrlHelper(ViewContext);
			var siteCssHref = urlHelper.Content("~/css/site.css");
			var previewTheme = ViewContext.HttpContext.Items[DasBlogLocationExpander.PreviewThemeKey] as string;
			var themeCssHref = previewTheme == null
				? dasBlogSettings.ThemeCssUrl
				: urlHelper.Content($"~/theme/{previewTheme}/custom.css?v={System.Guid.NewGuid():N}");

			var siteCss = $"<link rel=\"stylesheet\" href=\"{siteCssHref}\" />";
			var themeCss = $"<link rel=\"stylesheet\" href=\"{themeCssHref}\" />";

			output.Content.SetHtmlContent(siteCss + System.Environment.NewLine + themeCss);
		}
	}
}
