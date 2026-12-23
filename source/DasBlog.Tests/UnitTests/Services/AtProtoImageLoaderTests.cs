using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Web.Services;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class AtProtoImageLoaderTests
	{
		[Fact]
		public async Task LoadAsync_ExternalOrigin_DoesNotRequestImage()
		{
			var handler = new FakeHandler(Array.Empty<byte>(), "image/png");
			using var http = new HttpClient(handler);
			var loader = new AtProtoImageLoader(http);

			await Assert.ThrowsAsync<ArgumentException>(() => loader.LoadAsync(new Uri("https://example.com/blog/"), "https://other.example/image.png", CancellationToken.None));
			Assert.Equal(0, handler.Calls);
		}

		[Fact]
		public async Task LoadAsync_SameOriginPng_ReturnsBytesAndType()
		{
			var bytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0 };
			var handler = new FakeHandler(bytes, "image/png");
			using var http = new HttpClient(handler);
			var loader = new AtProtoImageLoader(http);

			var image = await loader.LoadAsync(new Uri("https://example.com/blog/"), "/images/image.png", CancellationToken.None);

			Assert.Equal(bytes, image.Bytes);
			Assert.Equal("image/png", image.ContentType);
			Assert.Equal(1, handler.Calls);
		}

		[Fact]
		public async Task LoadAsync_ImageOverLimit_RejectsResponse()
		{
			var handler = new FakeHandler(new byte[1_000_001], "image/png");
			using var http = new HttpClient(handler);
			var loader = new AtProtoImageLoader(http);

			await Assert.ThrowsAsync<System.IO.InvalidDataException>(() => loader.LoadAsync(new Uri("https://example.com/"), "/image.png", CancellationToken.None));
		}

		[Fact]
		public async Task LoadAsync_ContentDoesNotMatchImageType_RejectsResponse()
		{
			var handler = new FakeHandler(new byte[] { 1, 2, 3 }, "image/png");
			using var http = new HttpClient(handler);
			var loader = new AtProtoImageLoader(http);

			await Assert.ThrowsAsync<System.IO.InvalidDataException>(() => loader.LoadAsync(new Uri("https://example.com/"), "/image.png", CancellationToken.None));
		}

		private sealed class FakeHandler : HttpMessageHandler
		{
			private readonly byte[] bytes;
			private readonly string contentType;
			public int Calls { get; private set; }

			public FakeHandler(byte[] bytes, string contentType)
			{
				this.bytes = bytes;
				this.contentType = contentType;
			}

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Calls++;
				var content = new ByteArrayContent(bytes);
				content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
			}
		}
	}
}
