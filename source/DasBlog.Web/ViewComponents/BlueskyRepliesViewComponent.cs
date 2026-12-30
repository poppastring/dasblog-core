using System.Threading.Tasks;
using DasBlog.Services;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace DasBlog.Web.ViewComponents
{
	public class BlueskyRepliesViewComponent : ViewComponent
	{
		private readonly IDasBlogSettings settings;
		private readonly BlueskyRepliesService replies;

		public BlueskyRepliesViewComponent(IDasBlogSettings settings, BlueskyRepliesService replies)
		{
			this.settings = settings;
			this.replies = replies;
		}

		public async Task<IViewComponentResult> InvokeAsync(PostViewModel post, bool pinnedHome = false)
		{
			if (!settings.SiteConfiguration.EnableComments || !settings.SiteConfiguration.EnableBlueskyReplies ||
				post == null || !post.IsPublic ||
				!(pinnedHome ? settings.SiteConfiguration.ShowCommentsWhenViewingEntry : post.Comments?.ShowComments == true))
			{
				return Content(string.Empty);
			}

			var uri = post.BlueskyPostUri;
			if (string.IsNullOrWhiteSpace(uri))
			{
				return Content(string.Empty);
			}

			var result = await replies.GetRepliesAsync(uri.Trim(), HttpContext.RequestAborted);
			return View(result);
		}
	}
}
