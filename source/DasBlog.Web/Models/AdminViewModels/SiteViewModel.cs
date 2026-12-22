using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using DasBlog.Core.Common.Comments;
using DasBlog.Services.ConfigFile;

namespace DasBlog.Web.Models.AdminViewModels
{
	public class SiteViewModel : IValidatableObject
	{
		[DisplayName("Title")]
		[Description("Main title of the blog")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Please enter a blog title")]
		[StringLength(300, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string Title { get; set; }

		[DisplayName("Subtitle")]
		[Description("Subtitle of the blog")]
		[StringLength(300, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string Subtitle { get; set; }

		[DisplayName("Theme")]
		[Description("Allows you to select one of several themes in the 'themes' folder. You can also create your own theme folder and update this element accordingly")]
		[StringLength(300, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string Theme { get; set; }

		[DisplayName("Description")]
		[Description("A more detailed description of the blog")]
		[StringLength(300, MinimumLength = 0, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string Description { get; set; }

		[DisplayName("Site email contact")]
		[Description("The email that you want to be publicly available, it also shows up in the RSS feed")]
		[EmailAddress]
		public string Contact { get; set; }

		[DisplayName("Notification email")]
		[Description("Private email where notifications will be sent")]
		[DataType(DataType.EmailAddress, ErrorMessage = "Invalid Email Address")]
		public string NotificationEMailAddress { get; set; }

		[DisplayName("Root URL")]
		[Description("This is the most important element for you to change. This element contains the external root URL of you Weblog. All relative links are built using this value, instead of relying on the URL that was used for the incoming request, because that URL may not be what we want to have, especially when the URLs come through a complex redirect")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Please enter a valid site URL")]
		[DataType(DataType.Url, ErrorMessage = "Invalid URL format")]
		public string Root { get; set; }

		[DisplayName("Site copyright owner")]
		[Description("Name of the sites copyright owner")]
		[StringLength(300, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string Copyright { get; set; }

		[DisplayName("Front page day count")]
		[Description("The maximum number of days to appear on your home page")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Please enter a Front Page Day Count")]
		[Range(1, 10000, ErrorMessage = "Enter a value between  1 and 10000")]
		public int FrontPageDayCount { get; set; }

		[DisplayName("Front page entry count")]
		[Description("Number of blog posts on the home page of your blog")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Please enter a Front Page Entry Count")]
		[Range(1, 100, ErrorMessage = "Enter a value between  1 and 100")]
		public int FrontPageEntryCount { get; set; }

		[DisplayName("Front page category")]
		[Description("Default category of the front page")]
		public string FrontPageCategory { get; set; }

		[DisplayName("Entries per page")]
		[Description(@"Number of blog posts on the pages of your blog e.g \page\1, page\2, etc")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for Entries Per Page")]
		[Range(1, 100, ErrorMessage = "Enter a value between  1 and 100")]
		public int EntriesPerPage { get; set; }

		[DisplayName("Enable front page caching")]
		[Description("Uses standard web based caching on the server side (will increase memory usage).")]
		public bool EnableStartPageCaching { get; set; }

		[DisplayName("Enable progressive front page loading")]
		[Description("Adds a Load more posts button to the front page so older posts can be appended without leaving the page.")]
		public bool EnableProgressiveFrontPageLoading { get; set; }

		[DisplayName("Days to look ahead for content")]
		[Description("Looks for future posts for this number of days into the future")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for Content Look ahead Days")]
		[Range(0, 100, ErrorMessage = "Enter a value between  0 and 100")]
		public int ContentLookaheadDays { get; set; }

		[DisplayName("Home page summary mode")]
		[Description("Uses a compact summary layout for each post on the home page instead of showing full content")]
		public bool ShowItemSummaryInAggregatedViews { get; set; }

		[DisplayName("RSS day count")]
		[Description("Maximum number of days to appear in your RSS feed")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for RSS Day Count")]
		[Range(1, 1000, ErrorMessage = "Enter a value between  1 and 1000")]
		public int RssDayCount { get; set; }

		[DisplayName("RSS main entry count")]
		[Description("The number of entries permitted in the main RSS feed")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for RSS Main Entry Count")]
		[Range(1, 100, ErrorMessage = "Enter a value between  1 and 100")]
		public int RssMainEntryCount { get; set; }

		[DisplayName("RSS entry category count")]
		[Description("The number of entries permitted per RSS category feed")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for RSS Entry Count")]
		[Range(1, 100, ErrorMessage = "Enter a value between  1 and 100")]
		public int RssEntryCount { get; set; }

		[DisplayName("Enable RSS item footer")]
		[Description("Include the message defined in RssItemFooter in the RSS Feed")]
		public bool EnableRssItemFooters { get; set; }

		[DisplayName("RSS footer")]
		[Description("The message to include in the RSS footer")]
		[StringLength(300)]
		public string RssItemFooter { get; set; }

		[DisplayName("Include content in RSS Feed")]
		[Description("Allows you to include blog content in RSS feeds")]
		public bool AlwaysIncludeContentInRSS { get; set; }

		[DisplayName("Enable blog features")]
		[Description("Show archive, category, comments, and feed features. Leave enabled for normal blog behavior.")]
		public bool EnableBlogFeatures { get; set; }

		[DisplayName("Link hashtags to categories")]
		[Description("Turn hashtags in post text into category links without assigning categories to the post.")]
		public bool EnableRewritingHashtagsToCategoryLinks { get; set; }

		[DisplayName("Enable comments")]
		[Description("Allow comments on your blog posts")]
		public bool EnableComments { get; set; }

		[DisplayName("Bluesky account handle")]
		public string AtprotoAccountHandle { get; set; }

		[DisplayName("Trusted ATProto PDS HTTPS origin")]
		public string AtprotoPdsOrigin { get; set; }

		[DisplayName("Show Bluesky replies (experimental)")]
		public bool EnableBlueskyReplies { get; set; }

		[DisplayName("Enable custom Bluesky feed")]
		public bool EnableBlueskyFeed { get; set; }

		[DisplayName("Allow Markdown in comments")]
        [Description("Allow the use of Markdown In Comments")]
        public bool AllowMarkdownInComments { get; set; }

		[DisplayName("Enable comment days limitation")]
		[Description("Once enabled comments are allowed as defined by 'Days Comments Allowed'")]
		public bool EnableCommentDays { get; set; }

		[DisplayName("Number of days comments allowed")]
		[Description("The number of days a post can receive comments after publishing when 'Enable Comment Days' is set to true")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for Days Comments Allowed")]
		[Range(1, 500, ErrorMessage = "Enter a value between  1 and 500")]
		public int DaysCommentsAllowed { get; set; }

		[DisplayName("Always show comments")]
		[Description("Shows the comments associated with a blog post by default.")]
		public bool ShowCommentsWhenViewingEntry { get; set; }

		[DisplayName("Spam prevention question")]
		[Description("Cheesy Spam Question - Defines a question that end users need to answer before a comment is submitted (only enabled when CheesySpamA has a value).")]
		[StringLength(300, MinimumLength = 1, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string CheesySpamQ { get; set; }

		[DisplayName("Spam prevention answer")]
		[Description("Cheesy Spam Answer - Defines an answer that the commenters need to respond with in order to submit a comment (only enabled when CheesySpamQ has a val")]
		[StringLength(300, MinimumLength = 1, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string CheesySpamA { get; set; }


		[DisplayName("Additional Style Sources (separated by semicolons)")]
		[Description("Additional origins allowed to load styles from; built-in asset sources are always included.")]
		[StringLength(600, ErrorMessage = "{0} cannot exceed 600 characters")]
		public string SecurityStyleSources { get; set; }

		[DisplayName("Additional Script Sources (separated by semicolons)")]
		[Description("Additional origins allowed to load scripts from; built-in asset sources are always included.")]
		[StringLength(600, ErrorMessage = "{0} cannot exceed 600 characters")]
		public string SecurityScriptSources { get; set; }


		[DisplayName("Include post date in URLs")]
		[Description("Adds the publication date to generated post URLs using the format /yyyy/MM/dd/post-title.")]
		public bool EnableTitlePermaLinkUnique { get; set; }

		[DisplayName("Enable Blogger API")]
		[Description("")]
		public bool EnableBloggerApi { get; set; }
		
		[DisplayName("Preferred blogging API")]
		[Description("")]
		[StringLength(20, MinimumLength = 1, ErrorMessage = "{0} should be between 1 to 20 characters")]
		public string PreferredBloggingAPI { get; set; }

		[DisplayName("RSS channel image URL")]
		[Description("")]
		[StringLength(300, MinimumLength = 1, ErrorMessage = "{0} should be between 1 to 300 characters")]
		public string ChannelImageUrl { get; set; }

		[DisplayName("Content directory")]
		[Description("")]
		[StringLength(300, MinimumLength = 1, ErrorMessage = "{0} should be between 1 to 300 characters")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for Content Directory")]
		public string ContentDir { get; set; }

		[DisplayName("Logging directory")]
		[Description("")]
		[StringLength(300, MinimumLength = 1, ErrorMessage = "{0} should be between 1 to 300 characters")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for Logging Directory")]
		public string LogDir { get; set; }


		[DisplayName("Binaries directory")]
		[Description("")]
		[StringLength(300, MinimumLength = 1, ErrorMessage = "{0} should be between 1 to 300 characters")]
		[Required(AllowEmptyStrings = false, ErrorMessage = "Enter a value for Binaries Directory")]
		public string BinariesDir { get; set; }

		[DisplayName("Adjust time zone")]
		[Description("")]
		public bool AdjustDisplayTimeZone { get; set; }

		[DisplayName("Time zone index")]
		[Description("")]
		public decimal DisplayTimeZoneIndex { get; set; }

		[DisplayName("CDN from")]
		[Description("The part of your Root URL to replace with the CDN URL. (optional)")]
		public string CdnFrom { get; set; }

		[DisplayName("CDN to")]
		[Description("The CDN URL that will replace 'CDN from'. (optional)")]
		public string CdnTo { get; set; }

		[DisplayName("Comments require approval")]
		[Description("")]
		public bool CommentsRequireApproval { get; set; }

		[DisplayName("Send comment notification")]
		[Description("")]
		public bool SendCommentsByEmail { get; set; }

		[DisplayName("SMTP server")]
		[Description("")]
		public string SmtpServer { get; set; }

		[DisplayName("SMTP port")]
		[Description("")]
		public int SmtpPort { get; set; }

		[DisplayName("Mail provider")]
		[Description("")]
		public MailProviderType MailProvider { get; set; }

		[DisplayName("SMTP user name")]
		[Description("")]
		public string SmtpUserName { get; set; }
		
		[DisplayName("From email, user name when blank")]
		[Description("The from email address used for sending an email.  If this is blank, the SMTP User Name will be used.")]
		public string SmtpFromEmail { get; set; }
		[DisplayName("SMTP password")]
		[Description("")]
		[DataType(DataType.Password)]
		public string SmtpPassword { get; set; }

		[DisplayName("Use SSL with SMTP")]
		[Description("")]
		public bool UseSSLForSMTP { get; set; }

		[DisplayName("Authenticate with user name and password")]
		[Description("Passes the user name and password when authenticating the SMTP server")]
		public bool EnableSmtpAuthentication { get; set; }

		[DisplayName("Valid HTML Tags for comments")]
		[Description("")]
		public ValidCommentTagsViewModel [] ValidCommentTags { get;  set; }

		public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
		{
			var handle = AtprotoAccountHandle?.Trim();
			if (!string.IsNullOrEmpty(handle) && (handle.Length > 253 || !System.Text.RegularExpressions.Regex.IsMatch(handle,
				@"\A(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\z")))
				yield return new ValidationResult("Enter a domain handle without @, such as name.bsky.social.", new[] { nameof(AtprotoAccountHandle) });

			var pds = AtprotoPdsOrigin?.Trim();
			if (!string.IsNullOrEmpty(pds) && (!pds.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
				(pds.IndexOfAny(new[] { '/', '\\', '?', '#' }, 8) is var separator && separator >= 0 &&
					(separator != pds.Length - 1 || pds[separator] != '/')) ||
				!Uri.TryCreate(pds, UriKind.Absolute, out var uri) ||
				uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
				uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)))
				yield return new ValidationResult("Enter an HTTPS origin without credentials, path, query, or fragment.", new[] { nameof(AtprotoPdsOrigin) });
			if (MailProvider == MailProviderType.Custom)
			{
				yield break;
			}

			if (!EnableSmtpAuthentication)
			{
				yield return new ValidationResult("SMTP authentication must remain enabled for SendGrid and Brevo.", new[] { nameof(EnableSmtpAuthentication) });
			}

			if (string.IsNullOrWhiteSpace(SmtpUserName))
			{
				yield return new ValidationResult("SMTP username is required for the selected mail provider.", new[] { nameof(SmtpUserName) });
				yield break;
			}

			if (MailProvider == MailProviderType.SendGrid
				&& !string.Equals(SmtpUserName.Trim(), "apikey", StringComparison.OrdinalIgnoreCase))
			{
				yield return new ValidationResult("The SendGrid SMTP username must be 'apikey'.", new[] { nameof(SmtpUserName) });
			}

			if (MailProvider == MailProviderType.Brevo)
			{
				var validEmail = true;
				try
				{
					_ = new System.Net.Mail.MailAddress(SmtpUserName.Trim());
				}
				catch (FormatException)
				{
					validEmail = false;
				}

				if (!validEmail)
				{
					yield return new ValidationResult("The Brevo SMTP username must be a valid login email address.", new[] { nameof(SmtpUserName) });
				}
			}
		}

		public void NormalizeValidCommentTags()
		{
			if (ValidCommentTags == null)
			{
				return;
			}

			foreach (var validCommentTags in ValidCommentTags.Where(tags => tags != null))
			{
				validCommentTags.Tag = (validCommentTags.Tag ?? new List<TagViewModel>())
					.Where(tag => tag != null && !string.IsNullOrWhiteSpace(tag.Name))
					.Select(tag =>
					{
						tag.Name = tag.Name.Trim();
						return tag;
					})
					.GroupBy(tag => tag.Name, System.StringComparer.OrdinalIgnoreCase)
					.Select(group => group.First())
					.ToList();
			}
		}

		[DisplayName("Show comment count")]
		[Description("")]
		public bool ShowCommentCount { get; set; }

		[DisplayName("Use ASPX extensions (will not 301 redirect)")]
		[Description("")]
		public bool UseAspxExtension { get; set; }

		[DisplayName("Cookie Consent (GDPR Support)")]
		[Description("Help meet some of the EU General Data Protection Regulation (GDPR) requirements")]
		public bool CookieConsentEnabled { get; set; }

		[DisplayName("Additional Default Sources (separated by semicolons)")]
		[Description("Additional origins for other resources, images, and fonts; built-in asset sources are always included in their directives.")]
		[StringLength(600, ErrorMessage = "{0} cannot exceed 600 characters")]
		public string DefaultSources { get; set; }

		[DisplayName("Mastodon Server")]
		[Description("")]
		[DataType(DataType.Url, ErrorMessage = "Invalid URL format")]
		public string MastodonServerUrl { get; set; }

		[DisplayName("Mastodon Account (@username)")]
		[Description("")]
		[RegularExpression("(@)((?:[A-Za-z0-9-_]*))")]
		public string MastodonAccount { get; set; }

		[DisplayName("Pin this Post to the Home Page")]
		[Description("")]
		[DataType(DataType.Text, ErrorMessage = "Invalid Guid format")]
		public string PostPinnedToHomePage { get; set; }

		public bool EntryTitleAsLink { get; set; }
		public bool ObfuscateEmail { get; set; }
		public string ProfilesDir { get; set; }
		public string BinariesDirRelative { get; set; }
		public bool EnableTitlePermaLink { get; set; }
		public bool EnableTitlePermaLinkSpaces { get; set; }
		public string RssLanguage { get; set; }
		public bool EnableSearchHighlight { get; set; }
		public bool LogBlockedReferrals { get; set; }
		public bool CommentsAllowGravatar { get; set; }
		public string CommentsGravatarNoImgPath { get; set; }
		public string CommentsGravatarSize { get; set; }
		public string CommentsGravatarBorder { get; set; }
		public string CommentsGravatarRating { get; set; }
		public bool CommentsAllowHtml { get; set; }

		[DisplayName("Enable Spam Moderation")]
		[Description("When enabled, comments are checked against the Akismet service and any flagged as spam are held for moderation. Requires an Akismet API key.")]
		public bool EnableSpamModeration { get; set; }

		[DisplayName("Akismet API Key")]
		[Description("Your Akismet.com API key. Required if 'Enable Spam Moderation' is on. When configured, comments classified as spam by Akismet are held for moderation.")]
		[StringLength(100, ErrorMessage = "{0} should be between 1 to 100 characters")]
		public string AkismetAPIKey { get; set; }

		public bool EnableDailyReportEmail { get; set; }
		public bool EnableGeoRss { get; set; }
		public double DefaultLatitude { get; set; }
		public double DefaultLongitude { get; set; }
		public bool EnableDefaultLatLongForNonGeoCodedPosts { get; set; }
		public bool HtmlTidyContent { get; set; }
		public bool CategoryAllEntries { get; set; }
				public string AllowedHosts { get; set; }
			}
		}
