using System;
using System.Collections.Generic;

namespace WzComparerR2.MapRender.Particles
{
    internal static class ParticleCapacities
    {
        internal static Dictionary<ParticleDesc1, int> Build(object root, ParticleInputs inputs)
        {
            var sources = new Dictionary<ParticleDesc1, ParticleDesc1>();
            var result = new Dictionary<ParticleDesc1, int>();
            Collect(root, sources, result);
            var visiting = new HashSet<ParticleDesc1>();
            foreach (var desc in new List<ParticleDesc1>(result.Keys))
            {
                Resolve(desc, inputs, sources, result, visiting);
            }
            return result;
        }

        private static ParticleDesc1 First(object item)
        {
            if (item is ParticleDesc1 emitter)
            {
                return emitter;
            }
            if (item is ParticleTrack track)
            {
                return First(track.Item);
            }
            if (item is ParticleDesc3 group)
            {
                foreach (var child in group.Tracks)
                {
                    var result = First(child.Item);
                    if (result != null)
                    {
                        return result;
                    }
                }
            }
            return null;
        }

        private static void Collect(object item, Dictionary<ParticleDesc1, ParticleDesc1> sources, Dictionary<ParticleDesc1, int> counts)
        {
            if (item is ParticleDesc1 emitter)
            {
                counts[emitter] = -1;
            }
            else if (item is ParticleTrack track)
            {
                Collect(track.Item, sources, counts);
            }
            else if (item is ParticleDesc3 group)
            {
                foreach (var child in group.Tracks)
                {
                    Collect(child.Item, sources, counts);
                    if (child.LeaderIndex >= 0)
                    {
                        var source = First(group.Tracks.Find(candidate => candidate.Index == child.LeaderIndex)?.Item);
                        var target = First(child.Item);
                        if (source != null && target != null)
                        {
                            sources[target] = source;
                        }
                    }
                }
            }
        }

        private static int Resolve(ParticleDesc1 desc, ParticleInputs inputs, Dictionary<ParticleDesc1, ParticleDesc1> sources,
            Dictionary<ParticleDesc1, int> counts, HashSet<ParticleDesc1> visiting)
        {
            if (counts[desc] >= 0)
            {
                return counts[desc];
            }
            if (!visiting.Add(desc))
            {
                throw new NotSupportedException("Cyclic particle capacity dependency: " + desc.Name);
            }
            long count = desc.MaxParticleCount;
            if (!(desc is ParticleDesc2) && sources.TryGetValue(desc, out var source)
                && desc.SpawnSourceEvent >= 0 && desc.SpawnSourceEvent < desc.SourceEvents.Count)
            {
                int sourceCount = Resolve(source, inputs, sources, counts, visiting);
                var region = source.Events.Find(entry => entry.Name == desc.SourceEvents[desc.SpawnSourceEvent]);
                if (region != null)
                {
                    long eventCount = RoundPowerOfTwo((long)sourceCount * Math.Max(1, region.MaxEventsPerSource));
                    float maximumBurst = desc.BurstCountParameter?.Resolve(inputs).MaximumScalar() ?? desc.BurstCount;
                    long burst = Math.Max(1, (long)Math.Max(0, maximumBurst));
                    count = Math.Max(count, RoundPowerOfTwo(eventCount * burst));
                }
            }
            visiting.Remove(desc);
            return counts[desc] = (int)Math.Min(0x100000, Math.Max(0, count));
        }

        private static long RoundPowerOfTwo(long value)
        {
            long result = 1;
            while (result < value && result < 0x100000000L)
            {
                result <<= 1;
            }
            return value > 0 ? result : 0;
        }
    }
}
