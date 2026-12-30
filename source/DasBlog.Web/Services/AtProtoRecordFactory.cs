using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DasBlog.Core.Extensions;
using newtelligence.DasBlog.Runtime;

namespace DasBlog.Web.Services
{
	public static class AtProtoRecordFactory
	{
		public static JsonObject CreateAnnouncement(Entry entry, Uri canonicalUrl, JsonObject thumbnail = null, DateTime? createdUtc = null)
		{
			ArgumentNullException.ThrowIfNull(entry);
			ValidateWebUrl(canonicalUrl);
			var title = PlainText(entry.Title);
			var summary = GetSummary(entry);
			var link = canonicalUrl.AbsoluteUri;
			var displayLink = StringInfo.ParseCombiningCharacters(link).Length <= 100 ? link : "Read article";
			var prefix = title;
			if (!string.IsNullOrEmpty(summary) && !string.Equals(title, summary, StringComparison.Ordinal))
			{
				prefix += "\n\n" + summary;
			}
			var suffix = "\n\n" + displayLink;
			var availableGraphemes = 300 - StringInfo.ParseCombiningCharacters(suffix).Length;
			var availableBytes = 3000 - Encoding.UTF8.GetByteCount(suffix);
			prefix = Truncate(prefix, availableGraphemes, availableBytes);
			var text = prefix + suffix;
			var byteStart = Encoding.UTF8.GetByteCount(prefix + "\n\n");
			var byteEnd = byteStart + Encoding.UTF8.GetByteCount(displayLink);

			var result = new JsonObject
			{
				["$type"] = "app.bsky.feed.post",
				["text"] = text,
				["createdAt"] = Utc(createdUtc ?? entry.CreatedUtc),
				["facets"] = new JsonArray(new JsonObject
				{
					["index"] = new JsonObject { ["byteStart"] = byteStart, ["byteEnd"] = byteEnd },
					["features"] = new JsonArray(new JsonObject { ["$type"] = "app.bsky.richtext.facet#link", ["uri"] = link })
				}),
				["embed"] = new JsonObject
				{
					["$type"] = "app.bsky.embed.external",
					["external"] = new JsonObject
					{
						["uri"] = link,
						["title"] = Truncate(title, 300, 3000),
						["description"] = Truncate(summary, 300, 3000)
					}
				}
			};
			if (thumbnail != null)
			{
				result["embed"]["external"]["thumb"] = thumbnail.DeepClone();
			}
			return result;
		}

		public static JsonObject CreatePublication(Uri siteUrl, string title, string description)
		{
			ValidateWebUrl(siteUrl);
			if (string.IsNullOrWhiteSpace(title))
			{
				throw new ArgumentException("The publication requires a title.", nameof(title));
			}
			var result = new JsonObject
			{
				["$type"] = "site.standard.publication",
				["url"] = siteUrl.AbsoluteUri.TrimEnd('/'),
				["name"] = Truncate(PlainText(title), 500, 5000)
			};
			if (!string.IsNullOrWhiteSpace(description))
			{
				result["description"] = Truncate(PlainText(description), 3000, 30000);
			}
			return result;
		}

		public static JsonObject CreateDocument(Entry entry, Uri siteUrl, Uri canonicalUrl, string publicationUri, AtProtoRecordReference announcement, JsonObject coverImage = null)
		{
			ArgumentNullException.ThrowIfNull(entry);
			ValidateWebUrl(siteUrl);
			ValidateWebUrl(canonicalUrl);
			ArgumentException.ThrowIfNullOrWhiteSpace(publicationUri);
			var root = siteUrl.AbsoluteUri.TrimEnd('/');
			var canonical = canonicalUrl.AbsoluteUri;
			if (!canonical.StartsWith(root + "/", StringComparison.Ordinal))
			{
				throw new ArgumentException("The canonical post URL must be beneath the publication URL.", nameof(canonicalUrl));
			}
			var document = new JsonObject
			{
				["$type"] = "site.standard.document",
				["site"] = publicationUri,
				["path"] = canonical.Substring(root.Length),
				["title"] = Truncate(PlainText(entry.Title), 500, 5000),
				["description"] = Truncate(PlainText(string.IsNullOrWhiteSpace(entry.Description) ? entry.Title : entry.Description), 3000, 30000),
				["publishedAt"] = Utc(entry.CreatedUtc)
			};
			if (entry.ModifiedUtc > entry.CreatedUtc)
			{
				document["updatedAt"] = Utc(entry.ModifiedUtc);
			}
			var tags = entry.GetSplitCategories().Select(value => Truncate(value.Trim().TrimStart('#'), 128, 1280))
				.Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToArray();
			if (tags.Length > 0)
			{
				document["tags"] = new JsonArray(tags.Select(value => (JsonNode)JsonValue.Create(value)).ToArray());
			}
			if (announcement != null)
			{
				document["bskyPostRef"] = new JsonObject { ["uri"] = announcement.Uri, ["cid"] = announcement.Cid };
			}
			if (coverImage != null)
			{
				document["coverImage"] = coverImage.DeepClone();
			}
			return document;
		}

		private static string GetSummary(Entry entry)
		{
			var summary = entry.Description;
			if (string.IsNullOrWhiteSpace(summary))
			{
				summary = entry.Title;
			}
			return PlainText(summary);
		}

		private static string PlainText(string value) => (value ?? string.Empty).StripHTMLFromText();

		private static string Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);

		private static void ValidateWebUrl(Uri value)
		{
			if (value == null || !value.IsAbsoluteUri || value.Scheme != Uri.UriSchemeHttps ||
				!string.IsNullOrEmpty(value.UserInfo) || !string.IsNullOrEmpty(value.Query) || !string.IsNullOrEmpty(value.Fragment))
			{
				throw new ArgumentException("The publication and canonical post URLs must be HTTPS URLs without credentials, queries, or fragments.");
			}
		}

		internal static string Truncate(string value, int maxGraphemes, int maxBytes)
		{
			if (maxGraphemes <= 0 || maxBytes <= 0)
			{
				return string.Empty;
			}
			var result = new StringBuilder();
			var elements = StringInfo.GetTextElementEnumerator(value ?? string.Empty);
			var count = 0;
			var bytes = 0;
			while (elements.MoveNext())
			{
				var element = elements.GetTextElement();
				var elementBytes = Encoding.UTF8.GetByteCount(element);
				if (count == maxGraphemes || bytes + elementBytes > maxBytes)
				{
					break;
				}
				result.Append(element);
				count++;
				bytes += elementBytes;
			}
			return result.ToString().TrimEnd();
		}
	}
}
