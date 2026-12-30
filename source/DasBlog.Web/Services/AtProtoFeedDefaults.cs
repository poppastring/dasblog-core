using System;
using System.Globalization;
using DasBlog.Services.ConfigFile;

namespace DasBlog.Web.Services
{
	public static class AtProtoFeedDefaults
	{
		public static string GetServiceDid(string rootUrl)
		{
			if (!Uri.TryCreate(rootUrl, UriKind.Absolute, out var site) || site.Scheme != Uri.UriSchemeHttps ||
				site.HostNameType != UriHostNameType.Dns || !string.IsNullOrEmpty(site.UserInfo) ||
				!string.IsNullOrEmpty(site.Query) || !string.IsNullOrEmpty(site.Fragment))
			{
				return null;
			}

			var did = "did:web:" + site.IdnHost.ToLowerInvariant();
			if (!site.IsDefaultPort)
			{
				did += "%3A" + site.Port.ToString(CultureInfo.InvariantCulture);
			}
			return MetaTags.TryGetBlueskyFeedEndpoint(did, out _) ? did : null;
		}

		public static string GetFeedUri(string accountDid, string rootUrl)
		{
			if (!MetaTags.IsValidAtprotoDid(accountDid) || !Uri.TryCreate(rootUrl, UriKind.Absolute, out var site) ||
				GetServiceDid(rootUrl) == null)
			{
				return null;
			}

			var recordKey = "dasblog-" + site.IdnHost.ToLowerInvariant().Replace('.', '-');
			if (!site.IsDefaultPort)
			{
				recordKey += "-" + site.Port.ToString(CultureInfo.InvariantCulture);
			}
			return $"at://{accountDid}/app.bsky.feed.generator/{recordKey}";
		}

		public static bool TryGetFeedUrl(string feedUri, out string feedUrl)
		{
			feedUrl = null;
			feedUri = feedUri?.Trim();
			if (!MetaTags.IsValidBlueskyFeedUri(feedUri)) return false;

			var parts = feedUri.Substring(5).Split('/');
			var did = Uri.EscapeDataString(parts[0]).Replace("%3A", ":", StringComparison.Ordinal);
			feedUrl = $"https://bsky.app/profile/{did}/feed/{Uri.EscapeDataString(parts[2])}";
			return true;
		}

		public static string GetFeedName(string siteTitle) => LimitTextElements(siteTitle?.Trim(), 64);

		public static string GetFeedDescription(string siteDescription) => LimitTextElements(siteDescription?.Trim(), 300);

		private static string LimitTextElements(string value, int maximum)
		{
			if (string.IsNullOrEmpty(value))
			{
				return value;
			}

			var textElements = StringInfo.ParseCombiningCharacters(value);
			return textElements.Length <= maximum ? value : value[..textElements[maximum]];
		}
	}
}
