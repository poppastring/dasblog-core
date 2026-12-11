using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using DasBlog.Web.TagHelpers.Layout;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Moq;
using Xunit;

namespace DasBlog.Tests.UnitTests.UI
{
	public class AdminQuickAccessTagHelperTests
	{
		[Theory]
		[InlineData(null, null)]
		[InlineData("Cookies", null)]
		[InlineData("Cookies", "contributor")]
		[InlineData(null, "admin")]
		[Trait("Category", "UnitTest")]
		public async Task ProcessAsync_UserIsNotAuthenticatedAdmin_DoesNotRenderShortcut(string authenticationType, string role)
		{
			var htmlHelper = new Mock<IHtmlHelper>(MockBehavior.Strict);
			var helper = CreateHelper(htmlHelper, authenticationType, role);
			var (context, output) = CreateOutput();
			output.Content.SetHtmlContent("<main>Blog content</main>");

			await helper.ProcessAsync(context, output);

			Assert.Equal("<main>Blog content</main>", output.Content.GetContent());
			Assert.Empty(output.PostContent.GetContent());
			htmlHelper.VerifyNoOtherCalls();
		}

		[Theory]
		[InlineData("/admin", "")]
		[InlineData("/admin/", "")]
		[InlineData("/AdMiN/settings", "")]
		[InlineData("/admin/post/create", "")]
		[InlineData("/admin/themes/edit/custom", "/blog")]
		[Trait("Category", "UnitTest")]
		public async Task ProcessAsync_AdminManagementPage_DoesNotRenderShortcut(string path, string pathBase)
		{
			var htmlHelper = new Mock<IHtmlHelper>(MockBehavior.Strict);
			var helper = CreateHelper(htmlHelper, "Cookies", "admin");
			helper.ViewContext.HttpContext.Request.Path = path;
			helper.ViewContext.HttpContext.Request.PathBase = pathBase;
			var (context, output) = CreateOutput();
			output.Content.SetHtmlContent("<main>Admin content</main>");

			await helper.ProcessAsync(context, output);

			Assert.Equal("<main>Admin content</main>", output.Content.GetContent());
			Assert.Empty(output.PostContent.GetContent());
			htmlHelper.VerifyNoOtherCalls();
		}

		[Theory]
		[InlineData("/", "", null)]
		[InlineData("/administration-tips", "", null)]
		[InlineData("/admin-news", "/blog", null)]
		[InlineData("/", "/admin", null)]
		[InlineData("/admin/post/preview", "/blog", "_BlogPage")]
		[InlineData("/admin/themes/preview/custom", "", "_BlogPageSummary")]
		[Trait("Category", "UnitTest")]
		public async Task ProcessAsync_PublicPageOrPreview_AppendsShortcutAndPreservesBody(string path, string pathBase, string previewTemplate)
		{
			var htmlHelper = new Mock<IHtmlHelper>(MockBehavior.Strict);
			var contextualHelper = htmlHelper.As<IViewContextAware>();
			var helper = CreateHelper(htmlHelper, "Cookies", "admin");
			helper.ViewContext.HttpContext.Request.Path = path;
			helper.ViewContext.HttpContext.Request.PathBase = pathBase;
			helper.ViewContext.ViewData["PreviewTemplate"] = previewTemplate;
			contextualHelper.Setup(html => html.Contextualize(helper.ViewContext));
			htmlHelper.SetupGet(html => html.ViewData)
				.Returns(helper.ViewContext.ViewData);
			htmlHelper.Setup(html => html.PartialAsync("~/Views/Shared/_AdminQuickAccess.cshtml", null, It.IsAny<ViewDataDictionary>()))
				.ReturnsAsync(new HtmlString("<details>Admin links</details>"));
			var (context, output) = CreateOutput();
			output.Attributes.SetAttribute("class", "custom-theme");
			output.Content.SetHtmlContent("<main>Blog content</main>");
			output.PostContent.AppendHtml("<footer>Footer</footer>");

			await helper.ProcessAsync(context, output);

			Assert.Equal("body", output.TagName);
			Assert.Equal("custom-theme", output.Attributes["class"].Value);
			Assert.Equal("<main>Blog content</main>", output.Content.GetContent());
			Assert.Equal("<footer>Footer</footer><details>Admin links</details>", output.PostContent.GetContent());
			contextualHelper.Verify(html => html.Contextualize(helper.ViewContext), Times.Once);
		}

		private static AdminQuickAccessTagHelper CreateHelper(Mock<IHtmlHelper> htmlHelper, string authenticationType, string role)
		{
			var claims = new List<Claim>();
			if (role != null)
			{
				claims.Add(new Claim(ClaimTypes.Role, role));
			}

			return new AdminQuickAccessTagHelper(htmlHelper.Object)
			{
				ViewContext = new ViewContext
				{
					HttpContext = new DefaultHttpContext
					{
						User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType))
					},
					ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
				}
			};
		}

		private static (TagHelperContext context, TagHelperOutput output) CreateOutput()
		{
			var context = new TagHelperContext(new TagHelperAttributeList(), new Dictionary<object, object>(), Guid.NewGuid().ToString("N"));
			var output = new TagHelperOutput("body", new TagHelperAttributeList(), (_, _) =>
				Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
			return (context, output);
		}
	}
}
