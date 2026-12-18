using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace WzComparerR2.MapRender.Particles
{
    internal sealed class ParticleTrailHistory
    {
        internal ParticleComputeEmitter Source;
        internal readonly uint[] Connections;
        private readonly ParticleComputeEmitter target;
        private readonly ParticleDesc2 description;
        private readonly IRandom random;
        private readonly Dictionary<int, Strip> heads = new Dictionary<int, Strip>();
        private readonly List<Strip> strips = new List<Strip>();
        private uint serial;
        private double time, previousTargetTime;
        private int lastReceiveBucket;
        private readonly byte[] input;
        private readonly Predicate<Strip> expiredStrip;

        internal ParticleTrailHistory(ParticleComputeEmitter target, ParticleDesc2 description, IRandom random)
        {
            this.target = target;
            this.description = description;
            this.random = random;
            this.Connections = new uint[target.ParticleCount];
            this.input = new byte[(target.ParticleCount + 1) * target.TrailInputStride];
            this.expiredStrip = strip => strip.Points.Count == 0 && !strip.IsHead;
        }

        internal void Step(float dt, bool prewarm = false)
        {
            if (!this.target.PrepareStep(ref dt, this.target.Active, prewarm))
            {
                return;
            }
            if (this.target.Time < this.previousTargetTime)
            {
                this.strips.Clear();
                this.heads.Clear();
                this.time = 0;
                this.lastReceiveBucket = 0;
            }
            this.time += dt;
            foreach (var strip in this.strips)
            {
                this.TrimExpiredPoints(strip);
            }
            this.SampleSource();
            var input = this.input;
            Array.Clear(input, 0, input.Length);
            Array.Clear(this.Connections, 0, this.Connections.Length);
            int index = 0;
            int stripCount = 0;
            foreach (var strip in this.strips)
            {
                if (strip.Points.Count == 0)
                {
                    continue;
                }
                if (stripCount++ >= 2048 || index >= this.Connections.Length)
                {
                    break;
                }
                float length = strip.Points[strip.Points.Count - 1].Distance - strip.Points[0].Distance;
                float life = this.description.LifeTime * (this.description.SizeAffectsLife ? strip.Size : 1);
                for (int i = 0; i < Math.Min(strip.Points.Count, 512); i++)
                {
                    var point = strip.Points[i];
                    if (index >= this.Connections.Length - 1)
                    {
                        break;
                    }
                    int start = index * this.target.TrailInputStride;
                    int record = start;
                    float distance = point.Distance - strip.Points[0].Distance;
                    float progress = length > 0 ? distance / length : 0;
                    if (this.target.TrailInputStride == 44)
                    {
                        ParticleComputeEmitter.Put(input, start, (float)point.Death);
                        ParticleComputeEmitter.Put(input, start + 4, (float)point.Birth);
                        ParticleComputeEmitter.Put(input, start + 8, 2u);
                        ParticleComputeEmitter.Put(input, start + 12, strip.Id);
                        record += 16;
                    }
                    ParticleComputeEmitter.Put(input, record, point.Position.X);
                    ParticleComputeEmitter.Put(input, record + 4, point.Position.Y);
                    ParticleComputeEmitter.Put(input, record + 8, this.description.SizeAffectsWidth ? strip.Size : 1);
                    float age = life != 0 ? 1 - (float)((point.Death - this.time) / life) : 0;
                    ParticleComputeEmitter.Put(input, record + 12, (float)Math.Floor(age * 255) + MathHelper.Clamp(progress, 0, 0.9999f));
                    ParticleComputeEmitter.Put(input, record + 16, age);
                    ParticleComputeEmitter.Put(input, record + 20, this.description.StretchTexture ? progress : distance);
                    ParticleComputeEmitter.Put(input, record + 24, point.Color);
                    if (this.target.TrailInputStride == 32)
                    {
                        ParticleComputeEmitter.Put(input, record + 28, strip.Id);
                    }
                    this.Connections[index++] = strip.Id;
                }
                index++; // The cleared record terminates this strip, including a truncated final strip.
            }
            this.strips.RemoveAll(this.expiredStrip);
            this.target.SetTrailInput(input, dt);
            this.previousTargetTime = this.target.Time;
        }

        private void TrimExpiredPoints(Strip strip)
        {
            var points = strip.Points;
            int expired = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if (points[i].Death <= this.time)
                {
                    expired = i + 1;
                }
            }
            if (expired == points.Count)
            {
                points.Clear();
                return;
            }
            if (expired == 0)
            {
                return;
            }
            var boundary = points[expired - 1];
            var next = points[expired];
            float amount = (float)((this.time - boundary.Death) / (next.Death - boundary.Death));
            boundary.Position = Vector2.Lerp(boundary.Position, next.Position, amount);
            boundary.Distance = MathHelper.Lerp(boundary.Distance, next.Distance, amount);
            boundary.Birth = this.time - (boundary.Death - boundary.Birth);
            boundary.Death = this.time;
            points.RemoveRange(0, expired - 1);
            points[0] = boundary;
        }

        private void SampleSource()
        {
            if (this.Source == null || !this.target.Active)
            {
                if (this.description.DieWithSource)
                {
                    this.heads.Clear();
                    this.strips.Clear();
                }
                return;
            }
            int receiveBucket = (int)(this.time * this.description.ReceiveRate);
            var records = this.Source.DrawRecords(0);
            var endTimes = this.Source.SourceEndTimes();
            for (int i = 0; i < records.Length; i++)
            {
                var source = records[i];
                this.heads.TryGetValue(i, out var strip);
                if (source.Size.X == 0 || endTimes[i] <= this.Source.Time)
                {
                    if (strip != null && this.description.DieWithSource)
                    {
                        strip.Points.Clear();
                    }
                    if (strip != null)
                    {
                        strip.IsHead = false;
                    }
                    this.heads.Remove(i);
                    continue;
                }
                if (strip == null || strip.SourceId != source.Id)
                {
                    if (strip != null && this.description.DieWithSource)
                    {
                        strip.Points.Clear();
                    }
                    if (strip != null)
                    {
                        strip.IsHead = false;
                    }
                    strip = new Strip { Id = ++this.serial, SourceId = source.Id, IsHead = true, Accepted = this.random.NextPercent(this.description.Probability) };
                    this.heads[i] = strip;
                    this.strips.Add(strip);
                }
                if (!strip.Accepted)
                {
                    continue;
                }
                var position = this.Source.LocalSpace ? Vector2.Transform(source.Position, this.Source.Transform) : source.Position;
                strip.Size = source.Size.X;
                float life = this.description.LifeTime * (this.description.SizeAffectsLife ? strip.Size : 1);
                var point = new Point { Position = position, Color = source.Color, Birth = this.time, Death = this.time + life };
                if (strip.Points.Count > 0)
                {
                    var last = strip.Points[strip.Points.Count - 1];
                    point.Distance = last.Distance + Vector2.Distance(position, last.Position);
                }
                bool replace = strip.Points.Count > 1 && ((this.description.MinimumDistance != 0
                    && Vector2.DistanceSquared(position, strip.Points[strip.Points.Count - 1].Position) < this.description.MinimumDistance * this.description.MinimumDistance)
                    || (this.description.ReceiveRate != 0 && receiveBucket <= this.lastReceiveBucket));
                if (replace)
                {
                    strip.Points[strip.Points.Count - 1] = point;
                }
                else
                {
                    strip.Points.Add(point);
                }
            }
            this.lastReceiveBucket = receiveBucket;
        }

        private sealed class Strip
        {
            internal uint Id;
            internal uint SourceId;
            internal float Size;
            internal bool Accepted, IsHead;
            internal readonly List<Point> Points = new List<Point>();
        }

        private struct Point
        {
            internal Vector2 Position;
            internal float Distance;
            internal uint Color;
            internal double Birth, Death;
        }
    }
}
