using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace DasBlog.Web.TagHelpers.Layout
{
	[HtmlTargetElement("body")]
	public class AdminQuickAccessTagHelper : TagHelper
	{
		private readonly IHtmlHelper htmlHelper;

		public AdminQuickAccessTagHelper(IHtmlHelper htmlHelper)
		{
			this.htmlHelper = htmlHelper;
		}

		[ViewContext]
		[HtmlAttributeNotBound]
		public ViewContext ViewContext { get; set; }

		public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
		{
			var user = ViewContext.HttpContext.User;
			if (user.Identity?.IsAuthenticated != true || !user.IsInRole("admin"))
			{
				return;
			}

			if (ViewContext.HttpContext.Request.Path.StartsWithSegments("/admin")
				&& ViewContext.ViewData["PreviewTemplate"] is not string)
			{
				return;
			}

			((IViewContextAware)htmlHelper).Contextualize(ViewContext);
			output.PostContent.AppendHtml(await htmlHelper.PartialAsync("~/Views/Shared/_AdminQuickAccess.cshtml"));
		}
	}
}
