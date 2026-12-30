using AutoMapper;
using DasBlog.Core.Common;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.ActivityLogs;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services.Interfaces;
using DasBlog.Web.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NBR = newtelligence.DasBlog.Runtime;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using Markdig;
using DasBlog.Core.Extensions;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.Site;
using DasBlog.Services.FileManagement;
using Quartz.Util;

namespace DasBlog.Web.Controllers
{
	[Authorize]
	public class BlogPostController : DasBlogBaseController
	{
		private readonly IBlogManager blogManager;
		private readonly ICommentManager commentManager;
		private readonly ISearchManager searchManager;
		private readonly ICategoryManager categoryManager;
		private readonly IHttpContextAccessor httpContextAccessor;
		private readonly IDasBlogSettings dasBlogSettings;
		private readonly IMapper mapper;
		private readonly IFileSystemBinaryManager binaryManager;
		private readonly ILogger<BlogPostController> logger;
		private readonly IBlogPostViewModelCreator modelViewCreator;
		private readonly IMemoryCache memoryCache;
		private readonly IExternalEmbeddingHandler embeddingHandler;
		private readonly IDasBlogPathResolver pathResolver;

		public BlogPostController(
			IBlogManager blogManager,
			ICommentManager commentManager,
			ISearchManager searchManager,
			IHttpContextAccessor httpContextAccessor,
			IDasBlogSettings dasBlogSettings,
			IMapper mapper,
			ICategoryManager categoryManager,
			IFileSystemBinaryManager binaryManager,
			ILogger<BlogPostController> logger,
			IBlogPostViewModelCreator modelViewCreator,
			IMemoryCache memoryCache,
			IExternalEmbeddingHandler embeddingHandler,
			IDasBlogPathResolver pathResolver)
			: base(dasBlogSettings)
		{
			this.blogManager = blogManager;
			this.commentManager = commentManager;
			this.searchManager = searchManager;
			this.categoryManager = categoryManager;
			this.httpContextAccessor = httpContextAccessor;
			this.dasBlogSettings = dasBlogSettings;
			this.mapper = mapper;
			this.binaryManager = binaryManager;
			this.logger = logger;
			this.modelViewCreator = modelViewCreator;
			this.memoryCache = memoryCache;
			this.embeddingHandler = embeddingHandler;
			this.pathResolver = pathResolver;
		}

		[AllowAnonymous]
		public IActionResult Post(string posttitle, string day, string month, string year)
		{
			var lpvm = new ListPostsViewModel();

			var uniquelinkdate = ValidateUniquePostDate(year, month, day);

			var entry = blogManager.GetBlogPost(posttitle, uniquelinkdate);
			if (entry != null)
			{
				if (IsPinnedToHomePage(entry.EntryId))
				{
					return RedirectToAction("Index", "Home");
				}

				var pvm = mapper.Map<PostViewModel>(entry);
				pvm.Content = embeddingHandler.InjectCategoryLinksAsync(pvm.Content).GetAwaiter().GetResult();
				pvm.Content = embeddingHandler.InjectDynamicEmbeddingsAsync(pvm.Content).GetAwaiter().GetResult();
				pvm.Content = embeddingHandler.InjectIconsForBareLinksAsync(pvm.Content).GetAwaiter().GetResult();

				var lcvm = new ListCommentsViewModel
				{
					Comments = commentManager.GetComments(entry.EntryId, false)
									.Select(comment => mapper.Map<CommentViewModel>(comment)).ToList(),
					PostId = entry.EntryId,
					PostDate = entry.CreatedUtc,
					CommentUrl = dasBlogSettings.GetCommentViewUrl(posttitle),
					ShowComments = dasBlogSettings.SiteConfiguration.ShowCommentsWhenViewingEntry,
					AllowComments = entry.AllowComments
				};
				pvm.Comments = lcvm;

				if (!dasBlogSettings.SiteConfiguration.UseAspxExtension && httpContextAccessor.HttpContext.Request.Path.Value.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase))
				{
					return RedirectPermanent(pvm.PermaLink);
				}

				lpvm.Posts = new List<PostViewModel>() { pvm };
				return SinglePostView(lpvm, verifyDocument: true);
			}
			else
			{
				var sp = blogManager.GetStaticPage(posttitle);
				if (sp != null)
				{
					var spvm = mapper.Map<StaticPageViewModel>(sp);
					StaticPage(spvm);
					return View("LoadStaticPage", spvm);
				}

				return HandleMissingPublicRoute();
			}
		}

		[AllowAnonymous]
		[NoIndex]
		public IActionResult NotFoundPage()
		{
			return HandleMissingPublicRoute();
		}

		private IActionResult HandleMissingPublicRoute()
		{
			// A missing public route should resolve to a real 404 rather than silently
			// redirecting users to the site home page. If the blog defines a custom
			// 404 static page, render it while preserving the HTTP 404 status.
			var notFoundPage = blogManager.GetStaticPage("404");
			if (notFoundPage != null)
			{
				var notFoundVm = mapper.Map<StaticPageViewModel>(notFoundPage);
				StaticPage(notFoundVm);
				if (HttpContext != null)
				{
					HttpContext.Response.StatusCode = StatusCodes.Status404NotFound;
				}
				return View("LoadStaticPage", notFoundVm);
			}

			if (HttpContext != null)
			{
				HttpContext.Response.StatusCode = StatusCodes.Status404NotFound;
			}
			return View("NotFound");
		}

		[AllowAnonymous]
		[HttpGet("post/{postid:guid}")]
		public IActionResult PostGuid(Guid postid)
		{
			var lpvm = new ListPostsViewModel();
			var entry = blogManager.GetBlogPostByGuid(postid);
			if (entry != null)
			{
				if (IsPinnedToHomePage(entry.EntryId))
				{
					return RedirectToAction("Index", "Home");
				}

				var pvm = mapper.Map<PostViewModel>(entry);

				var lcvm = new ListCommentsViewModel
				{
					Comments = commentManager.GetComments(entry.EntryId, false)
									.Select(comment => mapper.Map<CommentViewModel>(comment)).ToList(),
					PostId = entry.EntryId,
					PostDate = entry.CreatedUtc,
					CommentUrl = dasBlogSettings.GetCommentViewUrl(entry.Title),
					ShowComments = dasBlogSettings.SiteConfiguration.ShowCommentsWhenViewingEntry,
					AllowComments = entry.AllowComments
				};
				pvm.Comments = lcvm;
				pvm.Content = embeddingHandler.InjectCategoryLinksAsync(pvm.Content).GetAwaiter().GetResult();
				pvm.Content = embeddingHandler.InjectIconsForBareLinksAsync(pvm.Content).GetAwaiter().GetResult();
				lpvm.Posts = new List<PostViewModel>() { pvm };

				return SinglePostView(lpvm, verifyDocument: true);
			}
			else
			{
				return NotFound();
			}
		}

		[HttpGet("admin/post/{postid:guid}/edit")]
		public IActionResult EditPost(Guid postid)
		{
			PostViewModel pvm = new PostViewModel();

			if (!string.IsNullOrEmpty(postid.ToString()))
			{
				var entry = blogManager.GetEntryForEdit(postid.ToString());
				if (entry != null)
				{
					pvm = mapper.Map<PostViewModel>(entry);
					pvm.PermaLink = dasBlogSettings.RelativeToRoot(pvm.PermaLink);
					modelViewCreator.AddAllLanguages(pvm);
					List<CategoryViewModel> allcategories = mapper.Map<List<CategoryViewModel>>(blogManager.GetCategories());

					foreach (var cat in allcategories)
					{
						if (pvm.Categories.Count(x => x.Category == cat.Category) > 0)
						{
							cat.Checked = true;
						}
					}

					pvm.AllCategories = allcategories;

					return View(pvm);
				}
			}

			return NotFound();
		}

		[HttpPost("admin/post/preview")]
		[ValidateAntiForgeryToken]
		[NoIndex]
		[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
		public async Task<IActionResult> PreviewPost(PostViewModel post)
		{
			if (!Guid.TryParse(post.EntryId, out var postId))
			{
				return NotFound();
			}

			var entry = blogManager.GetEntryForEdit(postId.ToString());
			if (entry == null)
			{
				return NotFound();
			}

			var preview = mapper.Map<PostViewModel>(entry);
			preview.Title = post.Title;
			preview.Content = post.Content ?? string.Empty;
			preview.Description = post.Description;
			preview.CreatedDateTime = post.CreatedDateTime;
			preview.AllowComments = post.AllowComments;
			preview.IsPublic = post.IsPublic;
			preview.Syndicated = post.Syndicated;
			preview.Language = post.Language;
			preview.Categories = post.AllCategories.Where(category => category.Checked).ToList();
			preview.HeroImageUrl = post.HeroImageUrl;
			preview.HeroImageAlt = post.HeroImageAlt;
			var heroImage = preview.Content.FindHeroImage();
			preview.ImageUrl = string.IsNullOrWhiteSpace(post.HeroImageUrl) ? heroImage.url : post.HeroImageUrl.Trim();
			preview.ImageAlt = string.IsNullOrWhiteSpace(post.HeroImageUrl) ? heroImage.alt : post.HeroImageAlt;
			preview.VideoUrl = preview.Content.FindFirstYouTubeVideo();
			preview.Comments = null;

			preview.Content = await embeddingHandler.InjectCategoryLinksAsync(preview.Content);
			preview.Content = await embeddingHandler.InjectDynamicEmbeddingsAsync(preview.Content);
			preview.Content = await embeddingHandler.InjectIconsForBareLinksAsync(preview.Content);

			var model = new ListPostsViewModel { Posts = new List<PostViewModel> { preview } };
			var isPinned = IsPinnedToHomePage(entry.EntryId);
			var result = isPinned ? AggregatePostView(model) : SinglePostView(model);
			if (isPinned)
			{
				ViewData[Constants.ShowPageControl] = true;
				ViewData[Constants.PageNumber] = 0;
				ViewData[Constants.PostCount] = model.Posts.Count;
				ViewData[Constants.EnableProgressiveFrontPageLoading] = dasBlogSettings.SiteConfiguration.EnableProgressiveFrontPageLoading;
			}
			ViewData["PreviewTemplate"] = result.ViewName;
			result.ViewName = "PreviewPost";
			return result;
		}

		private bool IsPinnedToHomePage(string entryId)
		{
			return Guid.TryParse(entryId, out var postId)
				&& Guid.TryParse(dasBlogSettings.SiteConfiguration.PostPinnedToHomePage, out var pinnedId)
				&& postId == pinnedId;
		}

		[HttpPost("admin/post/edit")]
		[ValidateAntiForgeryToken]
		public IActionResult EditPost(PostViewModel post, string submit, string confirmedOriginalTitle = null,
			string confirmedOriginalUrl = null, string confirmedNewTitle = null, string confirmedNewUrl = null)
		{
			// languages does not get posted as part of form
			modelViewCreator.AddAllLanguages(post);
			if (submit == Constants.BlogPostAddCategoryAction)
			{
				return HandleNewCategory(post);
			}

			if (submit == Constants.BlogPostClearHeroImageAction)
			{
				post.HeroImageUrl = string.Empty;
				post.HeroImageAlt = string.Empty;
				ModelState.Remove(nameof(post.HeroImageUrl));
				ModelState.Remove(nameof(post.HeroImageAlt));
			}

			ValidatePostName(post);
			if (!ModelState.IsValid)
			{
				return LocalRedirect(string.Format("~/admin/post/{0}/edit", post.EntryId));
			}

			if (!string.IsNullOrWhiteSpace(post.NewCategory))
			{
					ModelState.AddModelError(nameof(post.NewCategory),
						$"Please click 'Add' to add the category, \"{post.NewCategory}\" or clear the text before continuing");
					return LocalRedirect(string.Format("~/admin/post/{0}/edit", post.EntryId));
				}
			try
			{
				var entry = mapper.Map<NBR.Entry>(post);
				var original = blogManager.GetEntryForEdit(post.EntryId);
				if (original == null)
				{
					return NotFound();
				}

				var originalUrl = dasBlogSettings.RelativeToRoot(dasBlogSettings.GeneratePostUrl(original));
				var newUrl = dasBlogSettings.RelativeToRoot(dasBlogSettings.GeneratePostUrl(entry));
				var changed = !string.Equals(original.Title, entry.Title, StringComparison.Ordinal) ||
					!string.Equals(originalUrl, newUrl, StringComparison.Ordinal);
				var confirmed = submit == "ConfirmLinkChange" &&
					string.Equals(confirmedOriginalTitle, original.Title, StringComparison.Ordinal) &&
					string.Equals(confirmedOriginalUrl, originalUrl, StringComparison.Ordinal) &&
					string.Equals(confirmedNewTitle, entry.Title, StringComparison.Ordinal) &&
					string.Equals(confirmedNewUrl, newUrl, StringComparison.Ordinal);
				if (original.IsPublic && changed && !confirmed)
				{
					post.PermaLink = originalUrl;
					ViewData["OriginalPostTitle"] = original.Title;
					ViewData["OriginalPostUrl"] = originalUrl;
					ViewData["NewPostTitle"] = entry.Title;
					ViewData["NewPostUrl"] = newUrl;
					return View(post);
				}

				entry.Author = httpContextAccessor.HttpContext.User.Identity.Name;
				entry.Language = "en-us"; //TODO: We inject this fron http context?
				entry.ModifiedUtc = DateTime.UtcNow;
				entry.Latitude = null;
				entry.Longitude = null;

				BreakSiteCache();

				var sts = blogManager.UpdateEntry(entry);
				if (sts == NBR.EntrySaveState.Failed)
				{
						logger.LogError(new EventDataItem(EventCodes.Error, null, "Failed to edit blog post: {0}", entry.Title));
						ModelState.AddModelError("", "Failed to edit blog post. Please check Logs for more details.");
						return LocalRedirect(string.Format("~/admin/post/{0}/edit", post.EntryId));
					}

				logger.LogInformation(new EventDataItem(EventCodes.EntryChanged, null, "Blog post edited: {0}", entry.Title));

			}
			catch (Exception ex)
			{
					logger.LogError(new EventDataItem(EventCodes.Error, null, "Blog post edit failed: {0}", ex.Message));
					ModelState.AddModelError("", "Failed to edit blog post. Please check Logs for more details.");
					return LocalRedirect(string.Format("~/admin/post/{0}/edit", post.EntryId));
				}

			TempData["SuccessMessage"] = "Blog post updated successfully!";
			return LocalRedirect(string.Format("~/admin/post/{0}/edit", post.EntryId));
		}

		[HttpGet("admin/post/create")]
		public IActionResult CreatePost()
		{
			var post = modelViewCreator.CreateBlogPostVM();

			return View(post);
		}

		[HttpPost("admin/post/create")]
		public IActionResult CreatePost(PostViewModel post, string submit)
		{
			NBR.Entry entry = null;

			modelViewCreator.AddAllLanguages(post);
			if (submit == Constants.BlogPostAddCategoryAction)
			{
				return HandleNewCategory(post);
			}

			if (submit == Constants.BlogPostClearHeroImageAction)
			{
				post.HeroImageUrl = string.Empty;
				post.HeroImageAlt = string.Empty;
			}

			ValidatePostName(post);
			if (!ModelState.IsValid)
			{
				return View(post);
			}
			if (!string.IsNullOrWhiteSpace(post.NewCategory))
			{
				ModelState.AddModelError(nameof(post.NewCategory),
					$"Please click 'Add' to add the category, \"{post.NewCategory}\" or clear the text before continuing");
				return View(post);
			}

			try
			{
				entry = mapper.Map<NBR.Entry>(post);

				entry.Initialize();
				entry.Author = httpContextAccessor.HttpContext.User.Identity.Name;
				entry.Language = post.Language;
				entry.Latitude = null;
				entry.Longitude = null;
				entry.CreatedUtc = entry.ModifiedUtc = dasBlogSettings.GetCreateTime(post.CreatedDateTime);

				var sts = blogManager.CreateEntry(entry);
				if (sts != NBR.EntrySaveState.Added)
				{
					post.EntryId = entry.EntryId;
					ModelState.AddModelError("", "Failed to create blog post. Please check Logs for more details.");
					return View(post);
				}
			}
			catch (Exception ex)
			{
				logger.LogError(new EventDataItem(EventCodes.Error, null, "Blog post create failed: {0}", ex.Message));
				ModelState.AddModelError("", "Failed to edit blog post. Please check Logs for more details.");
			}

			if (entry != null)
			{
				logger.LogInformation(new EventDataItem(EventCodes.EntryAdded, null, "Blog post created: {0}", entry.Title));
			}

				BreakSiteCache();

				TempData["SuccessMessage"] = "Blog post created successfully!";
				return LocalRedirect(string.Format("~/admin/post/{0}/edit", entry.EntryId));
			}

		[HttpPost("admin/post/{postid:guid}/delete")]
		[ValidateAntiForgeryToken]
		public IActionResult DeletePost(Guid postid)
		{
			try
			{
				var entry = blogManager.GetBlogPostByGuid(postid);
				string entryTitle = entry?.Title ?? postid.ToString();

				blogManager.DeleteEntry(postid.ToString());

				logger.LogInformation(new EventDataItem(EventCodes.EntryDeleted, null, "Blog post deleted: {0}", entryTitle));
			}
			catch (Exception ex)
			{
				logger.LogError(new EventDataItem(EventCodes.Error, null, "Blog post delete failed: {0} {1}", postid.ToString(), ex.Message));
				RedirectToAction("Error");
			}

			BreakSiteCache();

			return RedirectToAction("Index", "Home");
		}

		[AllowAnonymous]
		[HttpGet("{posttitle}/comments")]
		[HttpGet("{year}/{month}/{day}/{posttitle}/comments")]
		[HttpGet("{posttitle}/comments/{commentid:guid}")]
		[HttpGet("post/{posttitle}/comments/{commentid:guid}")]
		public IActionResult Comment(string posttitle, string day, string month, string year)
		{
			ListPostsViewModel lpvm = null;
			NBR.Entry entry = null;
			var postguid = Guid.Empty;

			var uniquelinkdate = ValidateUniquePostDate(year, month, day);

			entry = blogManager.GetBlogPost(posttitle, uniquelinkdate);

			if (entry == null && Guid.TryParse(posttitle, out postguid))
			{
				entry = blogManager.GetBlogPostByGuid(postguid);

				var pvm = mapper.Map<PostViewModel>(entry);

				return RedirectPermanent(dasBlogSettings.GetCommentViewUrl(pvm.PermaLink));
			}

			if (entry != null)
			{
				lpvm = new ListPostsViewModel
				{
					Posts = new List<PostViewModel> { mapper.Map<PostViewModel>(entry) }
				};

				if (dasBlogSettings.SiteConfiguration.EnableComments)
				{
					var lcvm = new ListCommentsViewModel
					{
						Comments = commentManager.GetComments(entry.EntryId, false)
							.Select(comment => mapper.Map<CommentViewModel>(comment)).ToList(),
						PostId = entry.EntryId,
						PostDate = entry.CreatedUtc,
						CommentUrl = dasBlogSettings.GetCommentViewUrl(posttitle),
						ShowComments = true,
						AllowComments = entry.AllowComments
					};

					lpvm.Posts.First().Comments = lcvm;
				}
			}

			return SinglePostView(lpvm);
		}

		public IActionResult CommentError(AddCommentViewModel comment, List<string> errors)
		{
			ListPostsViewModel lpvm = null;
			NBR.Entry entry = null;
			var postguid = Guid.Parse(comment.TargetEntryId);
			entry = blogManager.GetBlogPostByGuid(postguid);
			if (entry != null)
			{
				lpvm = new ListPostsViewModel
				{
					Posts = new List<PostViewModel> { mapper.Map<PostViewModel>(entry) }
				};

				if (dasBlogSettings.SiteConfiguration.EnableComments)
				{
					var lcvm = new ListCommentsViewModel
					{
						Comments = commentManager.GetComments(entry.EntryId, false)
							.Select(comment => mapper.Map<CommentViewModel>(comment)).ToList(),
						PostId = entry.EntryId,
						PostDate = entry.CreatedUtc,
						CommentUrl = dasBlogSettings.GetCommentViewUrl(comment.TargetEntryId),
						ShowComments = true,
						AllowComments = entry.AllowComments
					};

					if (comment != null)
						lcvm.CurrentComment = comment;
					lpvm.Posts.First().Comments = lcvm;
					if (errors != null && errors.Count > 0)
						lpvm.Posts.First().ErrorMessages = errors;
				}
			}

			return SinglePostView(lpvm);
		}



		private IActionResult Comment(string posttitle)
		{
			return Comment(posttitle, string.Empty, string.Empty, string.Empty);
		}

		[AllowAnonymous]
		[HttpPost("post/comments")]
		public async Task<IActionResult> AddComment(AddCommentViewModel addcomment, CancellationToken cancellationToken)
		{
			List<string> errors = new List<string>();

			if (!ModelState.IsValid)
			{
				errors.Add("[Some of your entries are invalid]");
			}

			if (!dasBlogSettings.SiteConfiguration.EnableComments)
			{
				errors.Add("Comments are disabled on the site.");
			}

            if(dasBlogSettings.SiteConfiguration.AllowMarkdownInComments)
            {
                var pipeline = new MarkdownPipelineBuilder().UseReferralLinks("nofollow").Build();
                addcomment.Content = Markdown.ToHtml(addcomment.Content, pipeline);
            }

			// Optional in case of Captcha. Commenting the settings in the config file 
			// Will disable this check. People will typically disable this when using captcha.
			if (!string.IsNullOrEmpty(dasBlogSettings.SiteConfiguration.CheesySpamQ) &&
				!string.IsNullOrEmpty(dasBlogSettings.SiteConfiguration.CheesySpamA) &&
				dasBlogSettings.SiteConfiguration.CheesySpamQ.Trim().Length > 0 &&
				dasBlogSettings.SiteConfiguration.CheesySpamA.Trim().Length > 0)
			{
				if (string.Compare(addcomment.CheesyQuestionAnswered, dasBlogSettings.SiteConfiguration.CheesySpamA,
					StringComparison.OrdinalIgnoreCase) != 0)
				{
					errors.Add("Answer to Spam Question is invalid. Please enter a valid answer for Spam Question and try again.");
				}
			}


			if (errors.Count > 0)
			{
				return CommentError(addcomment, errors);
			}

			var commt = mapper.Map<NBR.Comment>(addcomment);
			commt.AuthorIPAddress = HttpContext.Connection.RemoteIpAddress.ToString();
			commt.AuthorUserAgent = HttpContext.Request.Headers["User-Agent"].ToString();
			commt.EntryId = Guid.NewGuid().ToString();
			commt.IsPublic = !dasBlogSettings.SiteConfiguration.CommentsRequireApproval;
			commt.CreatedUtc = commt.ModifiedUtc = DateTime.Now.ToUniversalTime();

			var state = await commentManager.AddCommentAsync(addcomment.TargetEntryId, commt, cancellationToken);

			if (state == NBR.CommentSaveState.Failed)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Failed to save comment: {0}", commt.TargetTitle));
				errors.Add("Failed to save comment.");
			}

			if (state == NBR.CommentSaveState.SiteCommentsDisabled)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Comments are closed for this post: {0}", commt.TargetTitle));
				errors.Add("Comments are closed for this post.");
			}

			if (state == NBR.CommentSaveState.PostCommentsDisabled)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Comment are currently disabled: {0}", commt.TargetTitle));
				errors.Add("Comment are currently disabled.");
			}

			if (state == NBR.CommentSaveState.NotFound)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Invalid Post Id: {0}", commt.TargetTitle));
				errors.Add("Invalid Post Id.");
			}

			if (errors.Count > 0)
			{
				return CommentError(addcomment, errors);
			}

			logger.LogInformation(new EventDataItem(EventCodes.CommentAdded, null, "Comment created on: {0}", commt.TargetTitle));
			BreakSiteCache();
			return Comment(addcomment.TargetEntryId);
		}

		[HttpDelete("admin/post/{postid:guid}/comments/{commentid:guid}")]
		public IActionResult DeleteComment(Guid postid, Guid commentid)
		{
			var state = commentManager.DeleteComment(postid.ToString(), commentid.ToString());

			if (state == NBR.CommentSaveState.Failed)
			{
				logger.LogError(new EventDataItem(EventCodes.Error, null, "Delete comment failed: {0}", postid.ToString()));
				return StatusCode(500);
			}

			if (state == NBR.CommentSaveState.NotFound)
			{
				return NotFound();
			}

			logger.LogInformation(new EventDataItem(EventCodes.CommentDeleted, null, "Comment deleted on: {0}", postid.ToString()));

			BreakSiteCache();

			return Ok();
		}

		[HttpPatch("admin/post/{postid:guid}/comments/{commentid:guid}")]
		public IActionResult ApproveComment(Guid postid, Guid commentid)
		{
			var state = commentManager.ApproveComment(postid.ToString(), commentid.ToString());

			if (state == NBR.CommentSaveState.Failed)
			{
				return StatusCode(500);
			}

			if (state == NBR.CommentSaveState.NotFound)
			{
				return NotFound();
			}

			logger.LogInformation(new EventDataItem(EventCodes.CommentApproved, null, "Comment approved on: {0}", postid.ToString()));

			BreakSiteCache();

			return Ok();
		}

		[HttpPatch("admin/post/{postid:guid}/comments/{commentid:guid}/unapprove")]
		public IActionResult UnapproveComment(Guid postid, Guid commentid)
		{
			var state = commentManager.UnapproveComment(postid.ToString(), commentid.ToString());

			if (state == NBR.CommentSaveState.Failed)
			{
				return StatusCode(500);
			}

			if (state == NBR.CommentSaveState.NotFound)
			{
				return NotFound();
			}

			logger.LogInformation(new EventDataItem(EventCodes.CommentChanged, null, "Comment moved back to pending on: {0}", postid.ToString()));

			BreakSiteCache();

			return Ok();
		}

		[HttpPatch("admin/post/{postid:guid}/comments/{commentid:guid}/spam")]
		public IActionResult MarkCommentAsSpam(Guid postid, Guid commentid)
		{
			var state = commentManager.MarkCommentAsSpam(postid.ToString(), commentid.ToString());

			if (state == NBR.CommentSaveState.Failed)
			{
				return StatusCode(500);
			}

			if (state == NBR.CommentSaveState.NotFound)
			{
				return NotFound();
			}

			logger.LogInformation(new EventDataItem(EventCodes.CommentChanged, null, "Comment marked as spam on: {0}", postid.ToString()));

			BreakSiteCache();

			return Ok();
		}

		[AllowAnonymous]
		[HttpGet("post/category/{category}")]
		public IActionResult GetCategory(string category)
		{
			if (string.IsNullOrWhiteSpace(category))
			{
				return RedirectToAction("Index", "Home");
			}

			var lpvm = new ListPostsViewModel();
			lpvm.Posts = categoryManager.GetEntries(category, httpContextAccessor.HttpContext.Request.Headers["Accept-Language"])
								.Select(entry => mapper.Map<PostViewModel>(entry)).ToList();

			DefaultPage();

			ViewData[Constants.ShowPageControl] = false;
			return View(BLOG_PAGE, lpvm);
		}

		[AllowAnonymous]
		[HttpPost("post/search", Name = Constants.SearcherRouteName)]
		public IActionResult Search(string searchText)
		{
			if (string.IsNullOrWhiteSpace(searchText))
			{
				return RedirectToAction("Index", "Home");
			}

			var lpvm = new ListPostsViewModel();
			var entries = searchManager.SearchEntries(WebUtility.HtmlEncode(searchText), Request.Headers["Accept-Language"])?.Where(e => e.IsPublic)?.ToList();

			if (entries != null)
			{
				lpvm.Posts = entries.Select(entry => mapper.Map<PostViewModel>(entry)).ToList();
				ViewData[Constants.ShowPageControl] = false;

				return View(BLOG_PAGE, lpvm);
			}

			return RedirectToAction("index", "home");
		}

		private IActionResult HandleNewCategory(PostViewModel post)
		{
			ModelState.ClearValidationState("");
			if (string.IsNullOrWhiteSpace(post.NewCategory))
			{
				ModelState.AddModelError(nameof(post.NewCategory),
					"To add a category you must enter some text in the box next to the 'Add' button before clicking 'Add'");
				return View(post);
			}

			var newCategory = post.NewCategory?.Trim();
			var newCategoryDisplayName = newCategory;
			var newCategoryUrl = NBR.Entry.InternalCompressTitle(newCategory);
			// Category names should not include special characters #200
			if (post.AllCategories.Any(c => c.CategoryUrl == newCategoryUrl))
			{
				ModelState.AddModelError(nameof(post.NewCategory), $"The category, {post.NewCategory}, already exists");
			}
			else
			{
				post.AllCategories.Add(new CategoryViewModel { Category = newCategoryDisplayName, CategoryUrl = newCategoryUrl, Checked = true });
				post.NewCategory = "";
				ModelState.Remove(nameof(post.NewCategory));    // ensure response refreshes page with view model's value
			}

			return View(post);
		}

		[HttpPost]
		[Route("api/image/upload")]
		public IActionResult UploadImage(IFormFile files, [FromForm] string path = null)
		{
			if (files == null || files.Length == 0)
			{
				return Json(new { success = false, message = "No file provided" });
			}

			if (!TryResolveBinaryDirectory(path, out _, out var relativePath))
			{
				return BadRequest(new { success = false, message = "Invalid upload directory" });
			}

			try
			{
				var fileName = Path.GetFileName(files.FileName.Replace('\\', '/'));
				if (!FileBrowserExtensions.Contains(Path.GetExtension(fileName)))
				{
					return BadRequest(new { success = false, message = "Only image and PDF files can be uploaded" });
				}

				var targetFileName = relativePath == "/" ? fileName : $"{relativePath.Trim('/')}/{fileName}";
				string imageUrl;
				using (var stream = files.OpenReadStream())
				{
					imageUrl = binaryManager.SaveFile(stream, targetFileName);
				}

				if (string.IsNullOrEmpty(imageUrl))
				{
					return Json(new { success = false, message = "Failed to save file" });
				}

				return Json(new { success = true, files = new[] { imageUrl }, path = relativePath });
			}
			catch (Exception e)
			{
				logger.LogError(e, "Image upload failed");
				return Json(new { success = false, message = $"Upload failed: {e.Message}" });
			}
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		[Route("api/image/create-folder")]
		public IActionResult CreateImageFolder([FromForm] string path = null, [FromForm] string name = null)
		{
			if (!IsValidImageFolderName(name))
			{
				return BadRequest(new { success = false, message = "Invalid folder name" });
			}

			if (!TryResolveBinaryDirectory(path, out var parentDirectory, out var relativePath))
			{
				return BadRequest(new { success = false, message = "Invalid folder path" });
			}

			if (relativePath != "/" && !Directory.Exists(parentDirectory))
			{
				return NotFound(new { success = false, message = "The selected parent directory does not exist" });
			}

			try
			{
				var newDirectory = Path.Combine(parentDirectory, name);
				if (Directory.Exists(newDirectory) || System.IO.File.Exists(newDirectory))
				{
					return Conflict(new { success = false, message = "A file or folder with that name already exists" });
				}

				Directory.CreateDirectory(newDirectory);
				return Json(new { success = true, data = new { code = 220 } });
			}
			catch (Exception e)
			{
				logger.LogError(e, "Failed to create image folder");
				return Json(new { success = false, message = $"Failed to create folder: {e.Message}" });
			}
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		[Route("api/image/delete-folder")]
		public IActionResult DeleteImageFolder([FromForm] string path = null, [FromForm] string name = null)
		{
			if (!IsValidImageFolderName(name))
			{
				return BadRequest(new { success = false, message = "Invalid folder name" });
			}

			if (!TryResolveBinaryDirectory($"{path}/{name}", out var directoryPath, out _))
			{
				return BadRequest(new { success = false, message = "Invalid folder path" });
			}

			try
			{
				if (!Directory.Exists(directoryPath))
				{
					return NotFound(new { success = false, message = "The selected folder does not exist" });
				}

				if (HasLinkedImageDirectory(directoryPath))
				{
					return BadRequest(new { success = false, message = "Linked directories cannot be deleted in the image browser." });
				}

				if (Directory.EnumerateFileSystemEntries(directoryPath).Any())
				{
					return Conflict(new { success = false, message = "The folder is not empty. Remove its contents before deleting it." });
				}

				Directory.Delete(directoryPath);
				return Json(new { success = true, message = $"Folder deleted: {name}", data = new { code = 220 } });
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				logger.LogError(e, "Failed to delete image folder");
				return StatusCode(StatusCodes.Status500InternalServerError, new { success = false, message = "Failed to delete folder. Check the application logs for details." });
			}
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		[Route("api/image/delete")]
		public IActionResult DeleteImage([FromForm] string path = null, [FromForm] string name = null)
		{
			if (!IsValidImageFolderName(name) || !FileBrowserExtensions.Contains(Path.GetExtension(name)))
			{
				return BadRequest(new { success = false, message = "Invalid file name" });
			}

			if (!TryResolveBinaryDirectory(path, out var directoryPath, out _))
			{
				return BadRequest(new { success = false, message = "Invalid image directory" });
			}

			try
			{
				var filePath = Path.Combine(directoryPath, name);
				if (!System.IO.File.Exists(filePath))
				{
					return NotFound(new { success = false, message = "The selected image does not exist" });
				}

				if (HasLinkedImageDirectory(directoryPath) || (System.IO.File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
				{
					return BadRequest(new { success = false, message = "Linked files or directories cannot be deleted in the image browser." });
				}

				System.IO.File.Delete(filePath);
				return Json(new { success = true, message = $"Image deleted: {name}", data = new { code = 220 } });
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				logger.LogError(e, "Failed to delete image");
				return StatusCode(StatusCodes.Status500InternalServerError, new { success = false, message = "Failed to delete image. Check the application logs for details." });
			}
		}

		private bool HasLinkedImageDirectory(string directoryPath)
		{
			var binaryRoot = Path.GetFullPath(pathResolver.BinariesPath);
			for (var directory = new DirectoryInfo(directoryPath); directory != null && Path.GetRelativePath(binaryRoot, directory.FullName) != "."; directory = directory.Parent)
			{
				if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
				{
					return true;
				}
			}

			return false;
		}

		private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
			{ ".jpg", ".jpeg", ".png", ".webp", ".gif", ".svg" };
		private static readonly HashSet<string> FileBrowserExtensions = new(ImageExtensions, StringComparer.OrdinalIgnoreCase)
			{ ".pdf" };

		private static bool IsValidImageFolderName(string name)
		{
			return !string.IsNullOrWhiteSpace(name) && name is not "." and not ".." &&
				!name.EndsWith('.') && !name.EndsWith(' ') &&
				!name.Contains('/') && !name.Contains('\\') && !name.Contains(':') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
		}

		[HttpGet]
		[Route("api/image/list")]
		public IActionResult ListImages([FromQuery] string path = null)
		{
			if (!TryResolveBinaryDirectory(path, out var directoryPath, out var relativePath))
			{
				return BadRequest(new { success = false, message = "Invalid image directory" });
			}

			try
			{
				if (!Directory.Exists(directoryPath))
				{
					if (relativePath != "/")
					{
						return NotFound(new { success = false, message = "The selected directory does not exist" });
					}

					return Json(new
					{
						success = true,
						data = new
						{
							sources = new[]
							{
								new { name = "default", baseurl = Url.Content($"~/{pathResolver.BinariesUrlRelativePath}/"), path = relativePath, files = Array.Empty<object>(), folders = Array.Empty<string>() }
							},
							code = 220
						}
					});
				}

				var files = Directory.GetFiles(directoryPath)
					.Where(file => FileBrowserExtensions.Contains(Path.GetExtension(file)))
					.Select(file =>
					{
						var info = new FileInfo(file);
						var isImage = ImageExtensions.Contains(Path.GetExtension(info.Name));
						return new
						{
							file = info.Name,
							name = info.Name,
							type = isImage ? "image" : "file",
							thumb = isImage ? info.Name : string.Empty,
							changed = info.LastWriteTime.ToString("MM/dd/yyyy hh:mm tt"),
							size = FormatFileSize(info.Length),
							isImage
						};
					})
					.OrderByDescending(file => file.changed)
					.ToList();
				var folders = Directory.GetDirectories(directoryPath)
					.Select(DirectoryName)
					.OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase)
					.ToList();
				if (relativePath != "/")
				{
					folders.Insert(0, "..");
				}

				return Json(new
				{
					success = true,
					data = new
					{
						sources = new[]
						{
							new
							{
								name = "default",
								baseurl = Url.Content($"~/{pathResolver.BinariesUrlRelativePath}/"),
								path = relativePath,
								files,
								folders
							}
						},
						code = 220
					}
				});
			}
			catch (Exception e)
			{
				logger.LogError(e, "Failed to list images");
				return Json(new { success = false, message = $"Failed to list images: {e.Message}" });
			}
		}

		private bool TryResolveBinaryDirectory(string path, out string directoryPath, out string relativePath)
		{
			directoryPath = null;
			relativePath = null;

			var segments = (path ?? string.Empty)
				.Replace('\\', '/')
				.Split('/', StringSplitOptions.RemoveEmptyEntries);
			if (segments.Any(segment => !IsValidImageFolderName(segment)))
			{
				return false;
			}

			var binaryRoot = Path.GetFullPath(pathResolver.BinariesPath);
			directoryPath = Path.GetFullPath(segments.Aggregate(binaryRoot, Path.Combine));
			var pathFromRoot = Path.GetRelativePath(binaryRoot, directoryPath);
			if (Path.IsPathRooted(pathFromRoot) || pathFromRoot == ".." || pathFromRoot.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
			{
				return false;
			}

			relativePath = segments.Length == 0 ? "/" : $"/{string.Join('/', segments)}/";
			return true;
		}

		private static string DirectoryName(string directoryPath)
		{
			return Path.GetFileName(directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
		}

		private static string FormatFileSize(long bytes)
		{
			if (bytes < 1024) return $"{bytes} B";
			if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
			return $"{bytes / (1024.0 * 1024.0):F1} MB";
		}

		private void ValidatePostName(PostViewModel post)
		{
			if(post.Title.IsNullOrWhiteSpace())
			{
				return;
			}

			var dt = ValidatePostDate(post);
			var entry = blogManager.GetBlogPost(post.Title.Replace(" ", string.Empty), dt);

			if (entry != null && string.Compare(entry.EntryId, post.EntryId, true) > 0)
			{
				ModelState.AddModelError(string.Empty, "A post with this title already exists. Titles must be unique");
			}
		}

		private DateTime? ValidateUniquePostDate(string year, string month, string day)
		{
			DateTime? LinkUniqueDate = null;

			if (dasBlogSettings.SiteConfiguration.EnableTitlePermaLinkUnique)
			{
				int.TryParse(string.Format("{0}{1}{2}", year, month, day), out var dayYear);

				if (dayYear > 0)
				{
					LinkUniqueDate = DateTime.ParseExact(dayYear.ToString(), "yyyyMMdd", null, DateTimeStyles.AdjustToUniversal);
				}
			}

			return LinkUniqueDate;
		}

		private DateTime? ValidatePostDate(PostViewModel postView)
		{
			if (!dasBlogSettings.SiteConfiguration.EnableTitlePermaLinkUnique)
			{
				return null;
			}

			return postView?.CreatedDateTime;
		}

		private void BreakSiteCache()
		{
			memoryCache.Remove(CACHEKEY_RSS);
			memoryCache.Remove(CACHEKEY_FRONTPAGE);
			memoryCache.Remove(CACHEKEY_ARCHIVE);
		}

	}
}
