using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using DasBlog.Core.Common;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.ActivityLogs;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Models.AdminViewModels;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Settings;
using DasBlog.Web.Services.Interfaces;
using Markdig;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NBR = newtelligence.DasBlog.Runtime;

namespace DasBlog.Web.Controllers
{
	[Authorize]
	[NoIndex]
	public class AdminController : DasBlogBaseController
	{
		private readonly IDasBlogSettings dasBlogSettings;
		private readonly IMastodonSettingsResolver mastodonSettingsResolver;
		private readonly IFileSystemBinaryManager fileSystemBinaryManager;
		private readonly IMapper mapper;
		private readonly IBlogManager blogManager;
		private readonly ICommentManager commentManager;
		private readonly IHostApplicationLifetime appLifetime;
		private readonly ILogger<AdminController> logger;
		private readonly IMemoryCache memoryCache;
		private readonly ISiteSecurityManager siteSecurityManager;
		private readonly IAdminSocialViewModelCreator adminSocialViewModelCreator;
		private readonly List<PostViewModel> posts = []; 	

		public AdminController(IDasBlogSettings dasBlogSettings, IMastodonSettingsResolver mastodonSettingsResolver, IFileSystemBinaryManager fileSystemBinaryManager, IMapper mapper,
								IBlogManager blogManager, ICommentManager commentManager, IHostApplicationLifetime appLifetime, ILogger<AdminController> logger, IMemoryCache memoryCache, ISiteSecurityManager siteSecurityManager,
								IAdminSocialViewModelCreator adminSocialViewModelCreator) : base(dasBlogSettings)
		{
			this.dasBlogSettings = dasBlogSettings;
			this.mastodonSettingsResolver = mastodonSettingsResolver;
			this.fileSystemBinaryManager = fileSystemBinaryManager;
			this.mapper = mapper;
			this.blogManager = blogManager;
			this.commentManager = commentManager;
			this.appLifetime = appLifetime;
			this.logger = logger;
			this.memoryCache = memoryCache;
			this.siteSecurityManager = siteSecurityManager;
			this.adminSocialViewModelCreator = adminSocialViewModelCreator;
			this.posts = blogManager.GetAllEntries()
								.Select(entry => mapper.Map<PostViewModel>(entry)).ToList();
		}

		[HttpGet]
		[Route("/admin")]
		[Route("/admin/settings")]
		public async Task<IActionResult> Settings(CancellationToken cancellationToken = default)
		{
			var dbsvm = new DasBlogSettingsViewModel();
			dbsvm.MetaConfig = mapper.Map<MetaViewModel>(dasBlogSettings.MetaTags);
			dbsvm.SiteConfig = mapper.Map<SiteViewModel>(dasBlogSettings.SiteConfiguration);
			dbsvm.SiteConfig.NormalizeValidCommentTags();
			dbsvm.Posts = posts;
			dbsvm.Categories = blogManager.GetCategories().Select(p => p.Name).ToList();

			if (string.IsNullOrWhiteSpace(dbsvm.MetaConfig.MastodonServerUrl))
			{
				dbsvm.MetaConfig.MastodonServerUrl = mastodonSettingsResolver.GetMastodonServerUrl();
			}

			if (string.IsNullOrWhiteSpace(dbsvm.MetaConfig.MastodonAccount))
			{
				dbsvm.MetaConfig.MastodonAccount = mastodonSettingsResolver.GetMastodonAccount();
			}

			await adminSocialViewModelCreator.PopulateAsync(dbsvm, cancellationToken);
			return View(dbsvm);
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		[Route("/admin/settings")]
		public async Task<IActionResult> Settings(DasBlogSettingsViewModel settings, CancellationToken cancellationToken = default)
		{
			settings.SiteConfig.NormalizeValidCommentTags();

			var hashtagLinksChanged = settings.SiteConfig.EnableRewritingHashtagsToCategoryLinks != dasBlogSettings.SiteConfiguration.EnableRewritingHashtagsToCategoryLinks;
			var effectiveSmtpPassword = string.IsNullOrEmpty(settings.SiteConfig.SmtpPassword)
				? dasBlogSettings.SiteConfiguration.SmtpPassword
				: settings.SiteConfig.SmtpPassword;

			if (settings.SiteConfig.MailProvider != MailProviderType.Custom
				&& string.IsNullOrWhiteSpace(effectiveSmtpPassword))
			{
				ModelState.AddModelError("SiteConfig.SmtpPassword", "An SMTP API key or password is required for the selected mail provider.");
			}

			//save settings and reload...
			if (ModelState.ErrorCount > 0)
			{
				settings.Posts = posts;
				settings.Categories = blogManager.GetCategories().Select(p => p.Name).ToList();
				await adminSocialViewModelCreator.PopulateAsync(settings, cancellationToken);
				return View("Settings", settings);
			}

			if (!settings.SiteConfig.EnableBlogFeatures)
			{
				settings.SiteConfig.EnableComments = false;
			}

			var site = mapper.Map<SiteConfig>(settings.SiteConfig);
			var meta = mapper.Map<MetaTags>(settings.MetaConfig);
			site.EnableStandardSitePublication = dasBlogSettings.SiteConfiguration.EnableStandardSitePublication;
			meta.StandardSitePublicationUri = dasBlogSettings.MetaTags.StandardSitePublicationUri;

			site.AtprotoAccountHandle = string.IsNullOrWhiteSpace(site.AtprotoAccountHandle) ? string.Empty : site.AtprotoAccountHandle.Trim();
			site.AtprotoPdsOrigin = string.IsNullOrWhiteSpace(site.AtprotoPdsOrigin) ? string.Empty : site.AtprotoPdsOrigin.Trim();
			site.SpamBlockingService = dasBlogSettings.SiteConfiguration.SpamBlockingService;

			// Preserve existing SMTP password if user didn't enter a new one
			// (password fields don't populate their values for security reasons)
			if (string.IsNullOrEmpty(site.SmtpPassword))
			{
				site.SmtpPassword = dasBlogSettings.SiteConfiguration.SmtpPassword;
			}

			// Mastodon settings are canonical in meta.config.
			// Persist explicit blanks when values are empty instead of backfilling.
			meta.MastodonServerUrl = string.IsNullOrWhiteSpace(meta.MastodonServerUrl)
				? string.Empty
				: meta.MastodonServerUrl.Trim();

			meta.MastodonAccount = string.IsNullOrWhiteSpace(meta.MastodonAccount)
				? string.Empty
				: meta.MastodonAccount.Trim();

			meta.TwitterCard = NormalizeTwitterCard(meta.TwitterCard);
			meta.TwitterSite = NormalizeTwitterHandle(meta.TwitterSite);
			meta.TwitterCreator = NormalizeTwitterHandle(meta.TwitterCreator);
			meta.TwitterImage = string.IsNullOrWhiteSpace(meta.TwitterImage) ? string.Empty : meta.TwitterImage.Trim();
			meta.PublisherType = MetaViewModel.NormalizePublisherType(meta.PublisherType);
			meta.BlueskyFeedUri = meta.BlueskyFeedUri?.Trim();
			meta.BlueskyFeedServiceDid = meta.BlueskyFeedServiceDid?.Trim();
			meta.StandardSitePublicationUri = string.IsNullOrWhiteSpace(meta.StandardSitePublicationUri)
				? string.Empty
				: meta.StandardSitePublicationUri.Trim();

			site.MastodonServerUrl = null;
			site.MastodonAccount = null;

			if (!fileSystemBinaryManager.SaveSiteConfig(site))
			{
				ModelState.AddModelError("", "Unable to save Site configuration file.");
				logger.LogError(new EventDataItem(EventCodes.Error, null, "Unable to save Site Config file"));
				settings.Posts = posts;
				await adminSocialViewModelCreator.PopulateAsync(settings, cancellationToken);
				return View("Settings", settings);
			}

			if (hashtagLinksChanged)
			{
				memoryCache.Remove(CACHEKEY_FRONTPAGE);
			}

			if (!fileSystemBinaryManager.SaveMetaConfig(meta))
			{
				ModelState.AddModelError("", "Unable to save Meta configuration file.");
				logger.LogError(new EventDataItem(EventCodes.Error, null, "Unable to save Meta Config file"));
				settings.Posts = posts;
				await adminSocialViewModelCreator.PopulateAsync(settings, cancellationToken);
				return View("Settings", settings);
			}

			logger.LogInformation(new EventDataItem(EventCodes.Site, null, "Site settings updated"));

			TempData["SuccessMessage"] = "Settings saved successfully!";
			return await Settings(cancellationToken);
		}

		[HttpGet]
		[Route("/admin/manage-comments")]
		[HttpGet("/admin/manage-comments/{postid}")]
		public IActionResult ManageComments(string postid)
		{
			var comments = new List<CommentAdminViewModel>();

			if (postid != null)
			{
				comments = commentManager.GetComments(postid, true).Select(comment => mapper.Map<CommentAdminViewModel>(comment)).ToList();
				ViewData[Constants.CommentShowPageControl] = false;
			}
			else
			{
				comments = commentManager.GetCommentsFrontPage().Select(comment => mapper.Map<CommentAdminViewModel>(comment)).ToList();
				ViewData[Constants.CommentShowPageControl] = true;
			}

			foreach (var cmt in comments)
			{
				cmt.Title = blogManager.GetBlogPostByGuid(new Guid(cmt.BlogPostId))?.Title;
			}

			var currentUser = siteSecurityManager.GetUserByDisplayName(User.Identity?.Name);

			// Pass user information to the view
			ViewData["CurrentUserDisplayName"] = currentUser?.DisplayName;
			ViewData["CurrentUserEmail"] = currentUser?.EmailAddress;
			ViewData["CurrentUserHomePage"] = dasBlogSettings.SiteConfiguration.Root;

			ViewData[Constants.CommentPageNumber] = 0;
			ViewData[Constants.CommentPostCount] = commentManager.GetCommentsForPage(1).Count;
			return View(comments.OrderByDescending(d => d.Date).ToList());
		}

		[HttpGet]
		[Route("/admin/manage-comments/page")]
		[HttpGet("/admin/manage-comments/page/{page}")]
		public IActionResult ManageCommentsByPage(int page) 
		{
			var comments = new List<CommentAdminViewModel>();

			if (page > 0)
			{
				comments = commentManager.GetCommentsForPage(page).Select(comment => mapper.Map<CommentAdminViewModel>(comment)).ToList();
			}
			else
			{
				comments = commentManager.GetCommentsFrontPage().Select(comment => mapper.Map<CommentAdminViewModel>(comment)).ToList();
			}

			foreach (var cmt in comments)
			{
				cmt.Title = blogManager.GetBlogPostByGuid(new Guid(cmt.BlogPostId))?.Title;
			}

			var currentUser = siteSecurityManager.GetUserByDisplayName(User.Identity?.Name);

			// Pass user information to the view
			ViewData["CurrentUserDisplayName"] = currentUser?.DisplayName;
			ViewData["CurrentUserEmail"] = currentUser?.EmailAddress;
			ViewData["CurrentUserHomePage"] = dasBlogSettings.SiteConfiguration.Root;

			ViewData[Constants.CommentShowPageControl] = true;
			ViewData[Constants.CommentPostCount] = commentManager.GetCommentsForPage(page + 1).Count;
			ViewData[Constants.CommentPageNumber] = page;

			return View("ManageComments", comments.OrderByDescending(d => d.Date).ToList());
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		[Route("/admin/add-admin-comment")]
		public async Task<IActionResult> AddAdminComment(AddCommentViewModel addcomment)
		{
			var errors = new List<string>();

			if (dasBlogSettings.SiteConfiguration.AllowMarkdownInComments)
			{
				var pipeline = new MarkdownPipelineBuilder().UseReferralLinks("nofollow").Build();
				addcomment.Content = Markdown.ToHtml(addcomment.Content, pipeline);
			}

			var commt = mapper.Map<NBR.Comment>(addcomment);
			commt.AuthorIPAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
			commt.AuthorUserAgent = HttpContext.Request.Headers["User-Agent"].ToString();
			commt.EntryId = Guid.NewGuid().ToString();
			commt.SpamState = NBR.SpamState.NotSpam; // always good from the admin
			commt.IsPublic = true; // Admin comments are always public
			commt.CreatedUtc = commt.ModifiedUtc = DateTime.UtcNow;

			var state = await commentManager.AddCommentAsync(addcomment.TargetEntryId, commt);

			if (state == NBR.CommentSaveState.Failed)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Failed to save admin comment: {0}", commt.TargetTitle));
				errors.Add("Failed to save comment.");
			}

			if (state == NBR.CommentSaveState.SiteCommentsDisabled)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Comments are closed for this post: {0}", commt.TargetTitle));
				errors.Add("Comments are closed for this post.");
			}

			if (state == NBR.CommentSaveState.PostCommentsDisabled)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Comments are currently disabled: {0}", commt.TargetTitle));
				errors.Add("Comments are currently disabled.");
			}

			if (state == NBR.CommentSaveState.NotFound)
			{
				logger.LogError(new EventDataItem(EventCodes.CommentBlocked, null, "Invalid Post Id: {0}", commt.TargetTitle));
				errors.Add("Invalid Post Id.");
			}

			if (errors.Count > 0)
			{
				TempData["ErrorMessage"] = string.Join(" ", errors);
				return RedirectToAction("ManageComments");
			}

			logger.LogInformation(new EventDataItem(EventCodes.CommentAdded, null, "Admin comment created on: {0}", commt.TargetTitle));
			BreakSiteCache();

			TempData["SuccessMessage"] = "Comment added successfully!";
			return RedirectToAction("ManageComments");
		}

		private static string NormalizeTwitterCard(string twitterCard)
		{
			if (string.Equals(twitterCard, "summary_large_image", StringComparison.OrdinalIgnoreCase))
			{
				return "summary_large_image";
			}

			return "summary";
		}

		private static string NormalizeTwitterHandle(string twitterHandle)
		{
			if (string.IsNullOrWhiteSpace(twitterHandle))
			{
				return string.Empty;
			}

			twitterHandle = twitterHandle.Trim();
			return twitterHandle.StartsWith("@", StringComparison.Ordinal) ? twitterHandle : $"@{twitterHandle}";
		}

		private void BreakSiteCache()
		{
			memoryCache.Remove(CACHEKEY_RSS);
			memoryCache.Remove(CACHEKEY_FRONTPAGE);
			memoryCache.Remove(CACHEKEY_ARCHIVE);
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		[Route("/admin/testemail")]
		public IActionResult TestEmail()
		{
			try
			{
				if (blogManager.SendTestEmail())
				{
					TempData["SuccessMessage"] = "Test email sent successfully!";
				}
				else
				{
					TempData["ErrorMessage"] = "Failed to send test email. Please check your SMTP settings and logs.";
				}
			}
			catch (FormatException ex)
			{
				logger.LogError(new EventDataItem(EventCodes.SmtpError, null, "Test email failed - invalid email format: {0}", ex.Message));
				TempData["ErrorMessage"] = "Invalid email address format. Please check SmtpFromEmail, SmtpUserName, NotificationEMailAddress, and Contact settings.";
			}
			catch (Exception ex)
			{
				logger.LogError(new EventDataItem(EventCodes.SmtpError, null, "Test email failed: {0}", ex.Message));
				TempData["ErrorMessage"] = $"Failed to send test email: {ex.Message}";
			}

			return RedirectToAction("Settings");
		}
	}
}
