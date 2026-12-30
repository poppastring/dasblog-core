using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DasBlog.Web.Services
{
	public sealed class AtProtoImageLoader
	{
		private const int MaximumImageBytes = 1_000_000;
		private readonly HttpClient client;

		public AtProtoImageLoader(HttpClient client)
		{
			this.client = client;
		}

		public async Task<AtProtoImage> LoadAsync(Uri siteUrl, string imageUrl, CancellationToken cancellationToken)
		{
			if (siteUrl == null || !siteUrl.IsAbsoluteUri || siteUrl.Scheme != Uri.UriSchemeHttps ||
				!Uri.TryCreate(siteUrl, imageUrl, out var image) || image.Scheme != Uri.UriSchemeHttps ||
				!string.Equals(siteUrl.IdnHost, image.IdnHost, StringComparison.OrdinalIgnoreCase) || siteUrl.Port != image.Port ||
				!string.IsNullOrEmpty(image.UserInfo))
			{
				throw new ArgumentException("The Bluesky preview image must be hosted on the site's HTTPS origin.", nameof(imageUrl));
			}

			using var response = await client.GetAsync(image, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			response.EnsureSuccessStatusCode();
			var contentType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
			if (contentType is not ("image/jpeg" or "image/png" or "image/gif" or "image/webp"))
			{
				throw new InvalidDataException("The Bluesky preview image must be a JPEG, PNG, GIF, or WebP image.");
			}
			if (response.Content.Headers.ContentLength > MaximumImageBytes)
			{
				throw new InvalidDataException("The Bluesky preview image exceeds one million bytes.");
			}

			using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
			using var output = new MemoryStream();
			var buffer = new byte[81920];
			int count;
			while ((count = await input.ReadAsync(buffer, cancellationToken)) > 0)
			{
				if (output.Length + count > MaximumImageBytes)
				{
					throw new InvalidDataException("The Bluesky preview image exceeds one million bytes.");
				}
				await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
			}
			var bytes = output.ToArray();
			if (!HasImageSignature(bytes, contentType))
			{
				throw new InvalidDataException("The Bluesky preview image does not match its content type.");
			}
			return new AtProtoImage(bytes, contentType);
		}

		private static bool HasImageSignature(byte[] bytes, string contentType) => contentType switch
		{
			"image/jpeg" => bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff,
			"image/png" => bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
			"image/gif" => bytes.AsSpan().StartsWith("GIF87a"u8) || bytes.AsSpan().StartsWith("GIF89a"u8),
			"image/webp" => bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),
			_ => false
		};
	}

	public sealed record AtProtoImage(byte[] Bytes, string ContentType);
}
