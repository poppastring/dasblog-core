using DasBlog.Web.Services;

namespace DasBlog.Web.Models.AdminViewModels
{
	public class BlueskySettingsViewModel
	{
		public string ConnectedDid { get; set; }
		public bool ConnectionStateError { get; set; }
		public AtProtoFeedStatus? FeedStatus { get; set; }
		public bool FeedStatusError { get; set; }
		public bool SavedFeedServiceEnabled { get; set; }
		public string SavedFeedUri { get; set; }
		public string FeedUrl { get; set; }
	}
}
