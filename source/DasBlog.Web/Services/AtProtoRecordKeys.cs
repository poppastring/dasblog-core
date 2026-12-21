using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DasBlog.Web.Services
{
	public static class AtProtoRecordKeys
	{
		private const string Alphabet = "234567abcdefghijklmnopqrstuvwxyz";

		public static bool IsTid(string key) => key != null && Regex.IsMatch(key, @"\A[234567abcdefghij][234567abcdefghijklmnopqrstuvwxyz]{12}\z", RegexOptions.CultureInvariant);

		public static string Document(Uri siteUrl, string entryId, DateTime createdUtc) => Announcement(siteUrl, entryId, createdUtc);

		public static string Publication(Uri siteUrl, DateTime createdUtc) => CreateTid(siteUrl, Guid.NewGuid().ToString("N"), createdUtc);

		public static string Announcement(Uri siteUrl, string entryId, DateTime createdUtc) => CreateTid(siteUrl, NormalizeEntryId(entryId), createdUtc);

		private static string CreateTid(Uri siteUrl, string seed, DateTime createdUtc)
		{
			var digest = Digest(siteUrl, seed);
			var seconds = new DateTimeOffset(DateTime.SpecifyKind(createdUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
			if (seconds < 0 || seconds > ((1L << 53) - 1) / 1_000_000)
			{
				throw new ArgumentOutOfRangeException(nameof(createdUtc), "The timestamp cannot be represented as an AT Protocol TID.");
			}
			var random = BinaryPrimitives.ReadUInt64BigEndian(digest);
			var micros = checked((ulong)seconds * 1_000_000 + random % 1_000_000);
			if (micros >= 1UL << 53)
			{
				throw new ArgumentOutOfRangeException(nameof(createdUtc), "The timestamp cannot be represented as an AT Protocol TID.");
			}
			var tid = (micros << 10) | ((random / 1_000_000) % 1024);
			var chars = new char[13];
			for (var index = chars.Length - 1; index >= 0; index--)
			{
				chars[index] = Alphabet[(int)(tid & 31)];
				tid >>= 5;
			}
			return new string(chars);
		}

		private static string NormalizeEntryId(string entryId)
		{
			if (!Guid.TryParse(entryId, out var guid))
			{
				throw new ArgumentException("The post identifier must be a GUID.", nameof(entryId));
			}
			return guid.ToString("N");
		}

		private static byte[] Digest(Uri siteUrl, string value)
		{
			if (siteUrl == null || !siteUrl.IsAbsoluteUri || siteUrl.Scheme != Uri.UriSchemeHttps ||
				!string.IsNullOrEmpty(siteUrl.UserInfo) || !string.IsNullOrEmpty(siteUrl.Query) || !string.IsNullOrEmpty(siteUrl.Fragment))
			{
				throw new ArgumentException("The site URL must be an HTTPS URL without credentials, a query, or a fragment.", nameof(siteUrl));
			}
			return SHA256.HashData(Encoding.UTF8.GetBytes(siteUrl.AbsoluteUri.TrimEnd('/') + "\n" + value));
		}
	}
}
