
using DasBlog.Core.Common;
using DasBlog.Core.Extensions;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Controllers;
using DasBlog.Web.Models.BlogViewModels;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DasBlog.Web.Settings
{
	public abstract class DasBlogBaseController : DasBlogController
	{
		private readonly IDasBlogSettings dasBlogSettings;
		protected const string BLOG_PAGE = "_BlogPage";
		protected const string BLOG_PAGESUMMARY = "_BlogPageSummary";
		protected const string BLOG_EMAIL_COMMENT_SUBJECT = "Weblog comment by {0} from {1} on {2}";
		protected const string BLOG_EMAIL_COMMENT_TEMPLATE_BODY = "@Model.Comment \r\n\r\n Comment Page @Model.CommentUrl \r\n Login and approve/delete the comment.";
		private const int META_DESCRIPTION_LENGTH = 160;
		protected readonly JsonSerializerOptions jsonSerializerOptions;

		protected DasBlogBaseController(IDasBlogSettings settings)
		{
			dasBlogSettings = settings;
			jsonSerializerOptions = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
		}

		protected ViewResult SinglePostView(ListPostsViewModel listPostsViewModel, bool verifyDocument = false)
		{
			SinglePost(listPostsViewModel?.Posts?.First(), verifyDocument);
			ViewData[Constants.ShowPageControl] = false;
			return View(BLOG_PAGE, listPostsViewModel);
		}

		protected ViewResult HomePageView(ListPostsViewModel listPostsViewModel, bool enableProgressiveLoading, bool canonicalHome = false)
		{
			ViewData[Constants.ShowPageControl] = true;
			ViewData[Constants.PageNumber] = 0;
			ViewData[Constants.PostCount] = listPostsViewModel.Posts.Count;
			ViewData[Constants.EnableProgressiveFrontPageLoading] = enableProgressiveLoading;
			var result = AggregatePostView(listPostsViewModel);
			var post = listPostsViewModel.Posts.Count == 1 ? listPostsViewModel.Posts[0] : null;
			if (canonicalHome && post != null && post.IsPublic
				&& System.Guid.TryParse(post.EntryId, out var postId)
				&& System.Guid.TryParse(dasBlogSettings.SiteConfiguration.PostPinnedToHomePage, out var pinnedId)
				&& postId == pinnedId)
			{
				ViewData["PinnedHomePost"] = true;
				SetDocumentLink(post, true);
			}
			return result;
		}

		protected ViewResult AggregatePostView(ListPostsViewModel listPostsViewModel)
		{
			DefaultPage();

			if (dasBlogSettings.SiteConfiguration.ShowItemSummaryInAggregatedViews)
			{
				return View(BLOG_PAGESUMMARY, listPostsViewModel);
			}

			return View(BLOG_PAGE, listPostsViewModel);
		}

		protected void SinglePost(PostViewModel post, bool verifyDocument = false)
		{
			DefaultPage();
			if (post != null)
			{
				ViewData["PageTitle"] = post.Title;
				ViewData["CreatedTime"] = post.CreatedDateTime.ToString("R");
				ViewData["ModifiedTime"] = post.ModifiedDateTime.ToString("R");
				if (string.IsNullOrEmpty(post.Description))
				{
					ViewData["Description"] = post.Content.StripHTMLFromText().CutLongString(META_DESCRIPTION_LENGTH);
				}
				else
				{
					ViewData["Description"] = post.Description.StripHTMLFromText().CutLongString(META_DESCRIPTION_LENGTH);
				}
				ViewData["PermaLink"] = dasBlogSettings.RelativeToRoot(post.PermaLink);
				ViewData["Keywords"] = string.Join(",", post.Categories.Select(x => x.Category).ToArray());
				ViewData["Canonical"] = dasBlogSettings.RelativeToRoot(post.PermaLink);
				ViewData["Author"] = dasBlogSettings.GetUserByEmail(post.Author)?.DisplayName ?? dasBlogSettings.SiteConfiguration.Copyright;
				ViewData["AuthorUrl"] = dasBlogSettings.GetBaseUrl();
				ViewData["PageImageUrl"] = (post.ImageUrl?.Length > 0) ? dasBlogSettings.RelativeToRoot(post.ImageUrl) : dasBlogSettings.MetaTags.TwitterImage;
				ViewData["PageVideoUrl"] = (post.VideoUrl?.Length > 0) ? dasBlogSettings.RelativeToRoot(post.VideoUrl) : string.Empty;
				ViewData["DatePublished"] = post.CreatedDateTime.ToUniversalTime().ToString("o");
				ViewData["DateModified"] = post.ModifiedDateTime.ToUniversalTime().ToString("o");
				ViewData["OgType"] = "article";
				SetDocumentLink(post, verifyDocument);
				ShowErrors(post);
			}
		}

		private void SetDocumentLink(PostViewModel post, bool verifyDocument)
		{
			ViewData["StandardSiteDocumentUri"] = verifyDocument && post.IsPublic
				&& dasBlogSettings.SiteConfiguration.EnableStandardSitePublication
				&& MetaTags.IsValidPublicationUri(dasBlogSettings.MetaTags.StandardSitePublicationUri)
				&& MetaTags.IsValidDocumentUri(post.StandardSiteDocumentUri)
				? post.StandardSiteDocumentUri.Trim() : null;
		}

		protected void StaticPage(StaticPageViewModel page)
		{
			var pageTitle = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(page.Name.Replace('-', ' ').Replace('_', ' '));
			DefaultPage(pageTitle);
			ViewData["Description"] = page.Name;
			ViewData["SchemaType"] = "WebPage";
			ViewData["OgType"] = "article";
		}

		private void ShowErrors(PostViewModel post)
        {
            if(post != null && post.Comments != null && post.Comments.CurrentComment != null && post.ErrorMessages != null && post.ErrorMessages.Count > 0)
            {
                foreach(string ErrorMessage in post.ErrorMessages)
                {
                    ModelState.AddModelError("", ErrorMessage);
                }
            }
        }

        protected void DefaultPage(string pageTitle = "")
		{
			ViewData["PermaLink"] = dasBlogSettings.GetBaseUrl();
			ViewData["TwitterCreator"] = dasBlogSettings.MetaTags.TwitterCreator;
			ViewData["TwitterImage"] = dasBlogSettings.MetaTags.TwitterImage;
			ViewData["TwitterSite"] = dasBlogSettings.MetaTags.TwitterSite;
			ViewData["TwitterCard"] = dasBlogSettings.MetaTags.TwitterCard;
			ViewData["OgType"] = dasBlogSettings.SiteConfiguration.EnableBlogFeatures ? "website" : "article";
			if (pageTitle.Length > 0)
			{
				var requestPath = ControllerContext?.HttpContext?.Request.Path.ToUriComponent().TrimStart('/');

				ViewData["PageTitle"] = string.Format("{0} - {1}", pageTitle, dasBlogSettings.SiteConfiguration.Title);
				ViewData["SiteTitle"] = dasBlogSettings.SiteConfiguration.Title;
				ViewData["Description"] = string.Format("{0} - {1}", pageTitle, dasBlogSettings.MetaTags.MetaDescription);
				ViewData["Keywords"] = string.Empty;
				ViewData["Canonical"] = string.IsNullOrEmpty(requestPath)
					? dasBlogSettings.SiteConfiguration.Root
					: dasBlogSettings.RelativeToRoot(requestPath);
				ViewData["Author"] = dasBlogSettings.SiteConfiguration.Copyright;
				ViewData["PageImageUrl"] = dasBlogSettings.MetaTags.TwitterImage;
				ViewData["PageVideoUrl"] = string.Empty;
				ViewData["PublisherType"] = dasBlogSettings.MetaTags.PublisherType;
				ViewData["PublisherName"] = dasBlogSettings.SiteConfiguration.Title;
				ViewData["PublisherUrl"] = dasBlogSettings.GetBaseUrl();
			}
			else
			{
				ViewData["PageTitle"] = dasBlogSettings.SiteConfiguration.Title;
				ViewData["SiteTitle"] = dasBlogSettings.SiteConfiguration.Title;
				ViewData["Description"] = dasBlogSettings.MetaTags.MetaDescription;
				ViewData["Keywords"] = dasBlogSettings.MetaTags.MetaKeywords;
				ViewData["Canonical"] = dasBlogSettings.SiteConfiguration.Root;
				ViewData["Author"] = dasBlogSettings.SiteConfiguration.Copyright;
				ViewData["PageImageUrl"] = dasBlogSettings.MetaTags.TwitterImage;
				ViewData["PageVideoUrl"] = string.Empty;
				ViewData["PublisherType"] = dasBlogSettings.MetaTags.PublisherType;
				ViewData["PublisherName"] = dasBlogSettings.SiteConfiguration.Title;
				ViewData["PublisherUrl"] = dasBlogSettings.GetBaseUrl();
			}
		}
	}
}
