using System;
using System.Collections.Generic;
using System.Linq;
using WzComparerR2.UnityLib.Unity;
using WzComparerR2.UnityLib.Wzjs;

namespace WzComparerR2.UnityLib.Classic
{
    internal sealed class UnitySoundGroup
    {
        internal UnityEntryLocation Metadata { get; set; }
        internal SortedDictionary<string, UnityEntryLocation> Clips { get; } = new SortedDictionary<string, UnityEntryLocation>(StringComparer.Ordinal);
    }

    internal sealed class UnitySoundIndex
    {
        private const string Prefix = "Assets/WzAssets/Sound/";
        private readonly SortedDictionary<string, Dictionary<string, UnitySoundGroup>> groups = new SortedDictionary<string, Dictionary<string, UnitySoundGroup>>(StringComparer.Ordinal);

        internal IEnumerable<string> Keys => this.groups.Keys;

        internal static bool TryNormalizePath(string path, out string region, out string key)
        {
            region = null;
            key = null;
            if (path == null || !path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int separator = path.IndexOf('/', Prefix.Length);
            if (separator <= Prefix.Length)
            {
                return false;
            }
            string relative = path.Substring(separator + 1);
            int extension = relative.LastIndexOf('.');
            if (extension < 0 || !IsSupportedExtension(relative.Substring(extension)))
            {
                return false;
            }
            key = relative.Substring(0, extension);
            int categoryEnd = key.IndexOf('/');
            if (categoryEnd <= 0 || categoryEnd == key.Length - 1)
            {
                key = null;
                return false;
            }
            region = path.Substring(Prefix.Length, separator - Prefix.Length);
            return true;
        }

        internal static bool IsSupportedExtension(string extension)
        {
            return string.Equals(extension, ".wzjson", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".wav", StringComparison.OrdinalIgnoreCase);
        }

        internal void Add(string region, string key, UnityEntryLocation location)
        {
            bool metadata = location.ClassId == UnityClassIds.MonoBehaviour;
            if (!metadata && location.ClassId != UnityClassIds.AudioClip)
            {
                return;
            }
            int separator = key.IndexOf('/', key.IndexOf('/') + 1);
            if (!metadata && separator < 0)
            {
                return;
            }
            string groupKey = separator < 0 ? key : key.Substring(0, separator);
            if (!this.groups.TryGetValue(groupKey, out var regions))
            {
                this.groups.Add(groupKey, regions = new Dictionary<string, UnitySoundGroup>(StringComparer.OrdinalIgnoreCase));
            }
            if (!regions.TryGetValue(region, out var group))
            {
                regions.Add(region, group = new UnitySoundGroup());
            }
            if (metadata)
            {
                group.Metadata = location;
            }
            else
            {
                group.Clips[key.Substring(separator + 1)] = location;
            }
        }

        internal UnitySoundGroup GetGroup(string key)
        {
            if (!this.groups.TryGetValue(key, out var regions))
            {
                return null;
            }
            return regions.OrderBy(pair => UnityCanvas.GetRegionPriority(pair.Key))
                .ThenBy(pair => pair.Key, StringComparer.Ordinal).First().Value;
        }
    }
}
