using System;
using System.Collections.Generic;
using System.Text;
using System.Xml.Serialization;

namespace DasBlog.Services.ConfigFile.Interfaces
{
	public interface IMetaTags
	{
		string MetaDescription { get; set; }
		string MetaKeywords { get; set; }
		string TwitterCard { get; set; }
		string TwitterSite { get; set; }
		string TwitterCreator { get; set; }
		string TwitterImage { get; set; }
		string PublisherType { get; set; }
		string MastodonServerUrl { get; set; }
		string MastodonAccount { get; set; }
		bool EnableBlueskyFeed { get; set; }
		string BlueskyFeedUri { get; set; }
		string BlueskyFeedServiceDid { get; set; }

		bool EnableStandardSitePublication { get; set; }
		string StandardSitePublicationUri { get; set; }
	}
}
