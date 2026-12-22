using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using Microsoft.AspNetCore.Mvc;
using newtelligence.DasBlog.Runtime;

namespace DasBlog.Web.Controllers
{
	public class BlueskyFeedController : Controller
	{
		private readonly IDasBlogSettings settings;
		private readonly IBlogDataService dataService;

		public BlueskyFeedController(IDasBlogSettings settings, IBlogDataService dataService)
		{
			this.settings = settings;
			this.dataService = dataService;
		}

		[HttpGet("/.well-known/did.json")]
		public IActionResult DidDocument()
		{
			if (!settings.SiteConfiguration.EnableBlueskyFeed) return NotFound();
			if (!IsConfigured(out var endpoint)) return StatusCode(503);
			return Json(new Dictionary<string, object>
			{
				["@context"] = new[] { "https://www.w3.org/ns/did/v1" },
				["id"] = settings.MetaTags.BlueskyFeedServiceDid.Trim(),
				["service"] = new[] { new { id = "#bsky_fg", type = "BskyFeedGenerator", serviceEndpoint = endpoint } }
			});
		}

		[HttpGet("/xrpc/app.bsky.feed.describeFeedGenerator")]
		public IActionResult Describe()
		{
			if (!settings.SiteConfiguration.EnableBlueskyFeed) return NotFound();
			if (!IsConfigured(out _)) return StatusCode(503);
			return Json(new { did = settings.MetaTags.BlueskyFeedServiceDid.Trim(), feeds = new[] { new { uri = settings.MetaTags.BlueskyFeedUri.Trim() } } });
		}

		[HttpGet("/xrpc/app.bsky.feed.getFeedSkeleton")]
		public IActionResult Skeleton(string feed, string limit, string cursor)
		{
			if (!settings.SiteConfiguration.EnableBlueskyFeed) return NotFound();
			if (!IsConfigured(out _)) return StatusCode(503);
			if (!string.Equals(feed, settings.MetaTags.BlueskyFeedUri.Trim(), StringComparison.Ordinal)) return BadRequest(new { error = "UnknownFeed" });
			if (limit != null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1 || parsed > 100)) return BadRequest(new { error = "InvalidRequest", message = "limit must be between 1 and 100" });
			var pageSize = limit == null ? 50 : int.Parse(limit, CultureInfo.InvariantCulture);
			long ticks = 0;
			string lastUri = null;
			if (cursor != null && !TryReadCursor(cursor, out ticks, out lastUri)) return BadRequest(new { error = "InvalidRequest", message = "Invalid cursor" });

			var now = DateTime.UtcNow;
			var posts = dataService.GetEntries(false)
				.Where(entry => entry.IsPublic && entry.CreatedUtc <= now && IsPostUri(entry.BlueskyPostUri))
				.Select(entry => new { Uri = entry.BlueskyPostUri, Ticks = entry.CreatedUtc.Ticks })
				.GroupBy(post => post.Uri, StringComparer.Ordinal)
				.Select(group => group.OrderByDescending(post => post.Ticks).First())
				.OrderByDescending(post => post.Ticks).ThenBy(post => post.Uri, StringComparer.Ordinal)
				.Where(post => cursor == null || post.Ticks < ticks || (post.Ticks == ticks && string.CompareOrdinal(post.Uri, lastUri) > 0))
				.Take(pageSize + 1).ToList();
			var page = posts.Take(pageSize).ToArray();
			var next = posts.Count > pageSize ? MakeCursor(page[^1].Ticks, page[^1].Uri) : null;
			var response = new Dictionary<string, object> { ["feed"] = page.Select(post => new { post = post.Uri }).ToArray() };
			if (next != null) response["cursor"] = next;
			return Json(response);
		}

		private bool IsConfigured(out string endpoint)
		{
			endpoint = null;
			return MetaTags.IsValidBlueskyFeedUri(settings.MetaTags.BlueskyFeedUri?.Trim()) &&
				MetaTags.TryGetBlueskyFeedEndpoint(settings.MetaTags.BlueskyFeedServiceDid?.Trim(), out endpoint);
		}

		private static bool IsPostUri(string uri)
		{
			return uri != null && uri.Length <= 600 && Regex.IsMatch(uri, @"\Aat://did:(?:plc:[a-z2-7]{24}|web:[a-zA-Z0-9.-]+(?:%3[Aa][0-9]+)?)/app\.bsky\.feed\.post/[a-zA-Z0-9_~.:-]{1,512}\z", RegexOptions.CultureInvariant) && !uri.EndsWith("/.", StringComparison.Ordinal) && !uri.EndsWith("/..", StringComparison.Ordinal);
		}

		private static string MakeCursor(long ticks, string uri)
		{
			return Convert.ToBase64String(Encoding.UTF8.GetBytes(ticks.ToString(CultureInfo.InvariantCulture) + "\n" + uri)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
		}

		private static bool TryReadCursor(string cursor, out long ticks, out string uri)
		{
			ticks = 0;
			uri = null;
			if (cursor.Length == 0 || cursor.Length > 1024 || !Regex.IsMatch(cursor, @"\A[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant)) return false;
			try
			{
				var encoded = cursor.Replace('-', '+').Replace('_', '/');
				encoded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
				var value = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)).Split('\n');
				if (value.Length != 2 || !long.TryParse(value[0], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || ticks < 0 || ticks > DateTime.MaxValue.Ticks || !IsPostUri(value[1])) return false;
				uri = value[1];
				return true;
			}
			catch (FormatException) { return false; }
		}
	}
}
