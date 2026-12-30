using System;
using DasBlog.Core.Security;
using DasBlog.Managers;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.AtProto.Interfaces;
using DasBlog.Services.ConfigFile;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Managers
{
	public class AtprotoPublicationManagerTests
	{
		[Theory]
		[InlineData(true, false)]
		[InlineData(false, true)]
		public void BlogManager_Save_QueuesCurrentVisibility(bool isPublic, bool deleted)
		{
			var data = new Mock<IBlogDataService>();
			data.Setup(d => d.SaveEntry(It.IsAny<Entry>(), It.IsAny<object[]>())).Returns(EntrySaveState.Updated);
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig());
			settings.SetupGet(s => s.MetaTags).Returns(new MetaTags());
			settings.Setup(s => s.RelativeToRoot(It.IsAny<string>())).Returns("https://example.test/post");
			var queue = new Mock<IAtprotoPublicationQueue>();
			var manager = new BlogManager(NullLogger<BlogManager>.Instance, settings.Object, data.Object, queue.Object);
			manager.UpdateEntry(new Entry { EntryId = "post", Title = "title", IsPublic = isPublic, PublishToBluesky = true });
			queue.Verify(q => q.Enqueue("post", deleted), Times.Once);
		}

		[Theory]
		[InlineData(false, false)]
		[InlineData(true, true)]
		public void BlogManager_Save_QueuesStandardSiteOnlyWhenEnabled(bool standardSiteEnabled, bool shouldQueue)
		{
			var data = new Mock<IBlogDataService>();
			data.Setup(d => d.SaveEntry(It.IsAny<Entry>(), It.IsAny<object[]>())).Returns(EntrySaveState.Updated);
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig { EnableStandardSitePublication = standardSiteEnabled });
			settings.SetupGet(s => s.MetaTags).Returns(new MetaTags());
			settings.Setup(s => s.RelativeToRoot(It.IsAny<string>())).Returns("https://example.test/post");
			var queue = new Mock<IAtprotoPublicationQueue>();
			var manager = new BlogManager(NullLogger<BlogManager>.Instance, settings.Object, data.Object, queue.Object);

			manager.UpdateEntry(new Entry { EntryId = "post", Title = "title", IsPublic = true });

			queue.Verify(q => q.Enqueue("post", false), shouldQueue ? Times.Once : Times.Never);
		}

		[Fact]
		public void BlogManager_FailedSave_DoesNotQueue()
		{
			var data = new Mock<IBlogDataService>();
			data.Setup(d => d.SaveEntry(It.IsAny<Entry>(), It.IsAny<object[]>())).Returns(EntrySaveState.Failed);
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig());
			settings.Setup(s => s.RelativeToRoot(It.IsAny<string>())).Returns("https://example.test/post");
			var queue = new Mock<IAtprotoPublicationQueue>();
			var manager = new BlogManager(NullLogger<BlogManager>.Instance, settings.Object, data.Object, queue.Object);
			manager.CreateEntry(new Entry { EntryId = "post", Title = "title", IsPublic = true });
			queue.Verify(q => q.Enqueue(It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
		}

		[Fact]
		public void BlogManager_QueueFailure_DoesNotUndoSaveOrDelete()
		{
			var entry = new Entry { EntryId = "post", Title = "title", IsPublic = true };
			var data = new Mock<IBlogDataService>();
			data.Setup(d => d.GetEntryForEdit("post")).Returns(entry);
			data.Setup(d => d.SaveEntry(It.IsAny<Entry>(), It.IsAny<object[]>())).Returns(EntrySaveState.Added);
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig());
			settings.SetupGet(s => s.MetaTags).Returns(new MetaTags());
			settings.Setup(s => s.RelativeToRoot(It.IsAny<string>())).Returns("https://example.test/post");
			var queue = new Mock<IAtprotoPublicationQueue>();
			queue.Setup(q => q.Enqueue(It.IsAny<string>(), It.IsAny<bool>())).Throws<InvalidOperationException>();
			var manager = new BlogManager(NullLogger<BlogManager>.Instance, settings.Object, data.Object, queue.Object);
			Assert.Equal(EntrySaveState.Added, manager.CreateEntry(entry));
			manager.DeleteEntry("post");
			data.Verify(d => d.DeleteEntry("post"), Times.Once);
			queue.Verify(q => q.Enqueue("post", true), Times.Once);
		}

		[Fact]
		public void XmlRpcManager_AllSaveApis_NotifyAfterSuccessfulSave()
		{
			var data = new Mock<IBlogDataService>();
			data.Setup(d => d.SaveEntry(It.IsAny<Entry>(), It.IsAny<object[]>())).Returns(EntrySaveState.Updated);
			data.Setup(d => d.GetEntryForEdit("post")).Returns(() => new Entry { EntryId = "post", IsPublic = true });
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig { EnableBloggerApi = true, EnableStandardSitePublication = true });
			settings.SetupGet(s => s.MetaTags).Returns(new MetaTags());
			var security = new Mock<ISiteSecurityManager>();
			security.Setup(s => s.GetUser("user")).Returns(new User { Password = "hash" });
			security.Setup(s => s.VerifyHashedPassword("hash", "password")).Returns(true);
			var queue = new Mock<IAtprotoPublicationQueue>();
			var manager = new XmlRpcManager(settings.Object, security.Object, Mock.Of<IFileSystemBinaryManager>(), data.Object,
				Mock.Of<ILoggingDataService>(), new HttpContextAccessor(), queue.Object, NullLogger<XmlRpcManager>.Instance);
			var post = new DasBlog.Services.XmlRpc.MetaWeblog.Post { title = "Title", description = "Body" };
			var bloggerId = manager.blogger_newPost("", "", "user", "password", "<title>Title</title>Body", true);
			var metaId = manager.metaweblog_newPost("", "user", "password", post, true);
			Assert.True(manager.metaweblog_editPost("post", "user", "password", post, false));
			Assert.True(manager.mt_setPostCategories("post", "user", "password", Array.Empty<DasBlog.Services.XmlRpc.MoveableType.Category>()));
			queue.Verify(q => q.Enqueue(bloggerId, false), Times.Once);
			queue.Verify(q => q.Enqueue(metaId, false), Times.Once);
			queue.Verify(q => q.Enqueue("post", true), Times.Once);
			queue.Verify(q => q.Enqueue("post", false), Times.Once);
		}
		[Theory]
		[InlineData(true, false)]
		[InlineData(false, true)]
		public void XmlRpcManager_BloggerSaveAndDelete_QueueEvents(bool publish, bool deleted)
		{
			var data = new Mock<IBlogDataService>();
			data.Setup(d => d.SaveEntry(It.IsAny<Entry>(), It.IsAny<object[]>())).Returns(EntrySaveState.Updated);
			data.Setup(d => d.GetEntryForEdit("post")).Returns(new Entry { EntryId = "post" });
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig { EnableBloggerApi = true, EnableStandardSitePublication = true });
			settings.SetupGet(s => s.MetaTags).Returns(new MetaTags());
			var security = new Mock<ISiteSecurityManager>();
			security.Setup(s => s.GetUser("user")).Returns(new User { Password = "hash" });
			security.Setup(s => s.VerifyHashedPassword("hash", "password")).Returns(true);
			var queue = new Mock<IAtprotoPublicationQueue>();
			var manager = new XmlRpcManager(settings.Object, security.Object, Mock.Of<IFileSystemBinaryManager>(), data.Object,
				Mock.Of<ILoggingDataService>(), new HttpContextAccessor(), queue.Object, NullLogger<XmlRpcManager>.Instance);
			Assert.True(manager.blogger_editPost("", "post", "user", "password", "<title>Title</title>text", publish));
			queue.Verify(q => q.Enqueue("post", deleted), Times.Once);
			Assert.True(manager.blogger_deletePost("", "post", "user", "password", true));
			queue.Verify(q => q.Enqueue("post", true), deleted ? Times.Exactly(2) : Times.Once());
		}
	}
}
