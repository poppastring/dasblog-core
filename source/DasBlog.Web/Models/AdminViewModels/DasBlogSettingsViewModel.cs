using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Models.BlogViewModels;

namespace DasBlog.Web.Models.AdminViewModels
{
	public class DasBlogSettingsViewModel : IValidatableObject
	{
		public MetaViewModel MetaConfig { get; set; }
		public SiteViewModel SiteConfig { get; set; }
		public BlueskySettingsViewModel Bluesky { get; set; } = new();
		public List<PostViewModel> Posts { get; set; }
		public IReadOnlyList<string> Categories { get; set; } = Array.Empty<string>();

		public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
		{
			if (SiteConfig?.EnableBlueskyFeed == true && MetaConfig != null)
			{
				if (!MetaTags.IsValidBlueskyFeedUri(MetaConfig.BlueskyFeedUri?.Trim()))
					yield return new ValidationResult("Connect a Bluesky account before enabling a custom feed.", new[] { "MetaConfig.BlueskyFeedUri" });
				if (!MetaTags.TryGetBlueskyFeedEndpoint(MetaConfig.BlueskyFeedServiceDid?.Trim(), out _))
					yield return new ValidationResult("A valid public HTTPS site URL is needed to serve the feed.", new[] { "MetaConfig.BlueskyFeedServiceDid" });
			}
		}
	}
}
