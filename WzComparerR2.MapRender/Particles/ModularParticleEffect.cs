using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WzComparerR2.MapRender.Particles
{
    internal sealed class ModularParticleEffect : IDisposable
    {
        internal readonly List<ParticleComputeEmitter> Emitters = new List<ParticleComputeEmitter>();
        internal readonly Dictionary<ParticleComputeEmitter, ParticleTrailHistory> Trails = new Dictionary<ParticleComputeEmitter, ParticleTrailHistory>();
        private readonly Node root;
        private readonly Func<ParticleDesc1, ParticleComputeEmitter> createEmitter;
        private readonly List<ParticleComputeEmitter> ordered = new List<ParticleComputeEmitter>();
        private readonly HashSet<ParticleComputeEmitter> warmed = new HashSet<ParticleComputeEmitter>();
        internal ParticleInputs Inputs { get; }
        private double remaining;

        internal ModularParticleEffect(object description, GraphicsDevice graphics, IRandom random, ParticleInputs inputs)
            : this(description, random, inputs, (desc, count) => new ParticleComputeEmitter(desc, graphics, random, inputs, count))
        {
        }

        internal ModularParticleEffect(object description, SharpDX.Direct3D11.Device device, SharpDX.Direct3D11.DeviceContext context, IRandom random, ParticleInputs inputs)
            : this(description, random, inputs, (desc, count) => new ParticleComputeEmitter(desc, device, context, random, inputs, count))
        {
        }

        private ModularParticleEffect(object description, IRandom random, ParticleInputs inputs, Func<ParticleDesc1, int, ParticleComputeEmitter> createEmitter)
        {
            this.Inputs = inputs;
            var capacities = ParticleCapacities.Build(description, inputs);
            this.createEmitter = desc => createEmitter(desc, capacities[desc]);
            try
            {
                this.root = new Node(description, random, this);
                this.root.ResolveLeaders(this);
                var visiting = new HashSet<ParticleComputeEmitter>();
                foreach (var emitter in this.Emitters)
                {
                    emitter.ConfigureSource(emitter.Source);
                    this.Order(emitter, visiting);
                }
                foreach (var trail in this.Trails)
                {
                    if (trail.Value.Source == null)
                    {
                        Trace.TraceWarning("Trail has no source emitter in its group: {0}", trail.Key.Description.Name);
                    }
                }
            }
            catch
            {
                this.Dispose();
                throw;
            }
        }

        internal void Update(TimeSpan elapsed)
        {
            if (this.Emitters.Count == 0)
            {
                return;
            }
            using (new ParticleComputeEmitter.ComputeScope(this.Emitters[0].Context))
            {
                const float step = 1f / 60;
                this.remaining += Math.Max(0, elapsed.TotalSeconds);
                for (int i = 0; this.remaining >= step && i < 600; i++)
                {
                    this.root.Step(step, true, Matrix.Identity, false);
                    this.Warm();
                    foreach (var emitter in this.ordered)
                    {
                        this.StepEmitter(emitter, step);
                    }
                    this.remaining -= step;
                }
            }
        }

        private void Order(ParticleComputeEmitter emitter, HashSet<ParticleComputeEmitter> visiting)
        {
            if (this.ordered.Contains(emitter))
            {
                return;
            }
            if (!visiting.Add(emitter))
            {
                throw new NotSupportedException("Cyclic particle leader dependency: " + emitter.Description.Name);
            }
            if (emitter.Source != null)
            {
                this.Order(emitter.Source, visiting);
            }
            visiting.Remove(emitter);
            this.ordered.Add(emitter);
        }

        private void StepEmitter(ParticleComputeEmitter emitter, float dt, bool prewarm = false)
        {
            if (this.Trails.TryGetValue(emitter, out var trail))
            {
                trail.Step(dt, prewarm);
            }
            else
            {
                emitter.Step(dt, emitter.Active, prewarm);
            }
        }

        private static ParticleComputeEmitter Leader(ParticleComputeEmitter emitter)
        {
            while (emitter.Source != null)
            {
                emitter = emitter.Source;
            }
            return emitter;
        }

        private void Warm()
        {
            foreach (var emitter in this.ordered)
            {
                if (emitter.Source != null || emitter.IsTrail || !emitter.Active || !this.warmed.Add(emitter))
                {
                    continue;
                }
                var desc = emitter.Description;
                if (!desc.Prewarm)
                {
                    continue;
                }
                float duration = desc.PrewarmTime > 0 ? desc.PrewarmTime : desc.LongestLifeTime;
                float fps = MathHelper.Clamp(desc.PrewarmFps > 0 ? desc.PrewarmFps : desc.DesignedFps, 1, 240);
                for (float left = Math.Min(Math.Max(0, duration), 120); left > 0;)
                {
                    float dt = Math.Min(left, 1 / fps);
                    foreach (var member in this.ordered)
                    {
                        if (Leader(member) == emitter)
                        {
                            this.StepEmitter(member, dt, true);
                        }
                    }
                    left -= dt;
                }
            }
        }

        public void Dispose()
        {
            foreach (var emitter in this.Emitters)
            {
                emitter.Dispose();
            }
            this.Emitters.Clear();
            this.Trails.Clear();
        }

        private sealed class Node
        {
            private readonly ParticleTrack track;
            private readonly ParticleComputeEmitter emitter;
            private readonly List<Node> children = new List<Node>();
            private readonly float seed;
            private double time;
            private long cycle;
            private readonly ModularParticleEffect owner;

            internal Node(object description, IRandom random, ModularParticleEffect owner)
            {
                this.owner = owner;
                this.seed = random.NextVar(0.5f, 0.5f);
                if (description is ParticleDesc1 desc)
                {
                    this.emitter = owner.createEmitter(desc);
                    owner.Emitters.Add(this.emitter);
                    if (desc is ParticleDesc2 trail)
                    {
                        owner.Trails.Add(this.emitter, new ParticleTrailHistory(this.emitter, trail, random));
                    }
                }
                else if (description is ParticleDesc3 group)
                {
                    this.track = group.Transform;
                    foreach (var child in group.Tracks)
                    {
                        this.children.Add(new Node(child, random, owner));
                    }
                }
                else if (description is ParticleTrack item)
                {
                    this.track = item;
                    this.children.Add(new Node(item.Item, random, owner));
                }
                else if (description != null)
                {
                    Trace.TraceWarning("Unsupported nested particle description: {0}", description.GetType().Name);
                }
            }

            private ParticleComputeEmitter FirstEmitter()
            {
                if (this.emitter != null)
                {
                    return this.emitter;
                }
                foreach (var child in this.children)
                {
                    var result = child.FirstEmitter();
                    if (result != null)
                    {
                        return result;
                    }
                }
                return null;
            }

            internal void ResolveLeaders(ModularParticleEffect owner)
            {
                foreach (var child in this.children)
                {
                    if (child.track?.LeaderIndex >= 0)
                    {
                        var target = child.FirstEmitter();
                        var sibling = this.children.Find(item => item.track?.Index == child.track.LeaderIndex);
                        var source = sibling?.FirstEmitter();
                        if (target != null)
                        {
                            if (source == null || source == target || source.IsTrail)
                            {
                                throw new NotSupportedException("Unresolved particle leader: " + target.Description.Name);
                            }
                            target.Source = source;
                            if (owner.Trails.TryGetValue(target, out var trail))
                            {
                                trail.Source = source;
                            }
                        }
                    }
                    child.ResolveLeaders(owner);
                }
            }

            internal void Step(float dt, bool active, Matrix transform, bool local)
            {
                if (this.track != null)
                {
                    if (active)
                    {
                        this.time += dt;
                    }
                    float delay = Math.Max(0, this.track.Delay?.Sample(0, this.seed).X ?? 0);
                    float duration = Math.Max(0, this.track.Duration?.Sample(0, this.seed).X ?? 0);
                    double phase = this.time - delay;
                    active &= phase >= 0 && (duration <= 0 || this.track.Loop || phase < duration);
                    if (active && duration > 0 && this.track.Loop)
                    {
                        long cycle = (long)(phase / duration);
                        if (this.cycle != cycle)
                        {
                            this.cycle = cycle;
                            foreach (var child in this.children)
                            {
                                child.Reset();
                            }
                        }
                        phase %= duration;
                    }
                    float t = this.track.AnimateProperties && duration > 0 ? MathHelper.Clamp((float)phase / duration, 0, 1) : 0;
                    var position = this.track.Position?.Sample(t, this.seed) ?? Vector4.Zero;
                    var scale = this.track.Scale?.Sample(t, this.seed) ?? Vector4.One;
                    float rotation = this.track.Rotation?.Sample(t, this.seed).X ?? 0;
                    transform = Matrix.CreateScale(scale.X, scale.Y, 1) * Matrix.CreateRotationZ(rotation) * Matrix.CreateTranslation(position.X, position.Y, 0) * transform;
                    if (this.track.LocalSpaceMode >= 0)
                    {
                        local = this.track.LocalSpaceMode != 0;
                    }
                }
                if (this.emitter != null)
                {
                    this.emitter.Transform = transform;
                    this.emitter.LocalSpace = local;
                    this.emitter.Active = active;
                }
                foreach (var child in this.children)
                {
                    child.Step(dt, active, transform, local);
                }
            }

            private void Reset()
            {
                this.time = 0;
                this.cycle = 0;
                if (this.emitter != null)
                {
                    this.owner.warmed.Remove(this.emitter);
                }
                this.emitter?.Reset();
                foreach (var child in this.children)
                {
                    child.Reset();
                }
            }
        }
    }
}
