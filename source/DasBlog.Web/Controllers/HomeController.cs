using System;
using System.Diagnostics;
using System.Linq;
using AutoMapper;
using DasBlog.Core.Common;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Web.Models;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services;
using DasBlog.Web.Settings;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace DasBlog.Web.Controllers
{
	public class HomeController : DasBlogBaseController
	{
		private readonly IBlogManager blogManager;
		private readonly IDasBlogSettings dasBlogSettings;
		private readonly IMapper mapper;
		private readonly ILogger<HomeController> logger;
		private readonly IPostListViewModelService postLists;

		public HomeController(IBlogManager blogManager, IDasBlogSettings dasBlogSettings, IMapper mapper,
			ILogger<HomeController> logger, IPostListViewModelService postLists) : base(dasBlogSettings)
		{
			this.blogManager = blogManager;
			this.dasBlogSettings = dasBlogSettings;
			this.mapper = mapper;
			this.logger = logger;
			this.postLists = postLists;
		}

		public IActionResult Index()
		{
			var model = postLists.GetHomePage(Request.Headers["Accept-Language"], SiteCacheSettings());
			return HomePageView(model, dasBlogSettings.SiteConfiguration.EnableProgressiveFrontPageLoading, canonicalHome: true);
		}

		[HttpGet("page")]
		public IActionResult Page()
		{
			return Index();
		}

		[HttpGet("page/{index:int}")]
		public IActionResult Page(int index)
		{
			if (index == 0)
			{
				return Index();
			}

			var lpvm = PagePosts(index);

			postLists.AddComments(lpvm);

			ViewData["Message"] = string.Format("Page...{0}", index);
			ViewData[Constants.ShowPageControl] = true;			
			ViewData[Constants.PageNumber] = index;
			ViewData[Constants.PostCount] = lpvm.Posts.Count;

			return AggregatePostView(lpvm);
		}

		[HttpGet("page/{index:int}/posts")]
		public IActionResult PagePostsPartial(int index)
		{
			if (index < 1)
			{
				return BadRequest();
			}

			var lpvm = PagePosts(index);

			if (lpvm.Posts.Count == 0)
			{
				return NoContent();
			}

			postLists.AddComments(lpvm);

			return PartialView(dasBlogSettings.SiteConfiguration.ShowItemSummaryInAggregatedViews ? "_BlogItemsSummary" : "_BlogItems", lpvm);
		}

		[NoIndex]
		public IActionResult Error()
		{
			try
			{
				var feature = HttpContext.Features.Get<IExceptionHandlerPathFeature>();
				if (feature != null)
				{
					logger.LogError(feature.Error, "Unhandled request error at {Path}; request ID {RequestId}",
						feature.Path, Activity.Current?.Id ?? HttpContext.TraceIdentifier);
				}
				return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });

			}
			catch (Exception ex)
			{
				logger.LogError(ex, ex.Message, null);
				return Content("DasBlog - an error occurred (and reporting gailed) - Click the browser 'Back' button to try using the application");
			}
		}

		private ListPostsViewModel PagePosts(int index)
		{
			return new ListPostsViewModel
			{
				Posts = blogManager.GetEntriesForPage(index, Request.Headers["Accept-Language"])
								.Select(entry => mapper.Map<PostViewModel>(entry)).ToList()
			};
		}
	}
}

