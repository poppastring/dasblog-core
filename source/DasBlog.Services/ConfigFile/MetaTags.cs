using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using DasBlog.Services.ConfigFile.Interfaces;

namespace DasBlog.Services.ConfigFile
{
	[Serializable]
	[XmlType("MetaTags")]
	public class MetaTags : IMetaTags
    {
		[XmlElement("MetaDescription")]
		public string MetaDescription { get; set; }

		[XmlElement("MetaKeywords")]
		public string MetaKeywords  { get; set; }

		[XmlElement("TwitterCard")]
		public string TwitterCard  { get; set; }

		[XmlElement("TwitterSite")]
		public string TwitterSite  { get; set; }

		[XmlElement("TwitterCreator")]
		public string TwitterCreator { get; set; }

		[XmlElement("TwitterImage")]
		public string TwitterImage  { get; set; }

		[XmlElement("PublisherType")]
		public string PublisherType { get; set; }

		[XmlElement("MastodonServerUrl")]
		public string MastodonServerUrl { get; set; }

		[XmlElement("MastodonAccount")]
		public string MastodonAccount { get; set; }

		[XmlElement("EnableStandardSitePublication")]
		public bool EnableStandardSitePublication { get; set; }

		[XmlElement("StandardSitePublicationUri")]
		public string StandardSitePublicationUri { get; set; }

		public bool EnableBlueskyFeed { get; set; }
		public string BlueskyFeedUri { get; set; }
		public string BlueskyFeedServiceDid { get; set; }

		public static bool IsValidBlueskyFeedUri(string uri)
		{
			return uri != null && uri.Length <= 2048 && Regex.IsMatch(uri, @"\Aat://did:(?:plc:[a-z2-7]{24}|web:[a-zA-Z0-9.-]+(?:%3[Aa][0-9]+)?)/app\.bsky\.feed\.generator/[a-zA-Z0-9_~.:-]{1,512}\z", RegexOptions.CultureInvariant) && !uri.EndsWith("/.", StringComparison.Ordinal) && !uri.EndsWith("/..", StringComparison.Ordinal);
		}

		public static bool TryGetBlueskyFeedEndpoint(string did, out string endpoint)
		{
			endpoint = null;
			if (did == null || !Regex.IsMatch(did, @"\Adid:web:[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?(?:%3A[0-9]{1,5})?\z", RegexOptions.CultureInvariant)) return false;
			var host = did.Substring(8).Replace("%3A", ":");
			if (!Uri.TryCreate("https://" + host, UriKind.Absolute, out var uri) || uri.HostNameType != UriHostNameType.Dns || uri.Host != host.Split(':')[0] || uri.Port == 0) return false;
			endpoint = uri.GetLeftPart(UriPartial.Authority);
			return true;
		}

		public static bool IsValidAtprotoDid(string did)
		{
			return !string.IsNullOrEmpty(did) && did.Length <= 2048
				&& Regex.IsMatch(did, @"\Adid:[a-z]+:[a-zA-Z0-9._:%-]*[a-zA-Z0-9._-]\z", RegexOptions.CultureInvariant);
		}

		public static bool IsValidStandardSiteUri(string uri, string collection)
		{
			if (string.IsNullOrWhiteSpace(uri) || uri.Length > 2048 || string.IsNullOrEmpty(collection))
			{
				return false;
			}

			var parts = uri.Trim().Split('/');
			if (parts.Length != 5 || parts[0] != "at:" || parts[1] != string.Empty || parts[3] != collection)
			{
				return false;
			}

			var authority = parts[2];
			var validDid = Regex.IsMatch(authority, @"\Adid:[a-z]+:(?:[a-zA-Z0-9._:-]|%[0-9A-Fa-f]{2})*[a-zA-Z0-9._-]\z", RegexOptions.CultureInvariant);
			var validHandle = authority.Length <= 253 && Regex.IsMatch(authority, @"\A(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\z", RegexOptions.CultureInvariant);
			return (validDid || validHandle) && parts[4] != "." && parts[4] != ".."
				&& Regex.IsMatch(parts[4], @"\A[a-zA-Z0-9._~:-]{1,512}\z", RegexOptions.CultureInvariant);
		}

		public static bool IsValidPublicationUri(string uri)
		{
			return IsValidStandardSiteUri(uri, "site.standard.publication");
		}

		public static bool IsValidDocumentUri(string uri)
		{
			return IsValidStandardSiteUri(uri, "site.standard.document");
		}
	}
}
