using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharpDX.Direct3D11;
using WzComparerR2.Rendering;
using Buffer = SharpDX.Direct3D11.Buffer;
using Texture2D = Microsoft.Xna.Framework.Graphics.Texture2D;

namespace WzComparerR2.MapRender.Particles
{
    internal sealed partial class ParticleComputeEmitter
    {
        internal ParticleComputeEmitter Source { get; set; }
        internal ParticleInputs Inputs => this.inputs;
        internal int DrawStartSlot => this.drawStartSlot;
        private int drawStartSlot;
        private readonly ParticleInputs inputs;
        private readonly List<ModuleBuffer> moduleBuffers = new List<ModuleBuffer>();
        private readonly int[] eventBases = new int[4], eventCaps = new int[4], sourceBases = new int[4], sourceCaps = new int[4];
        private Buffer eventBuffer, cursorBuffer;
        private ShaderResourceView eventView, eventCountsView, cursorView;
        private ShaderResourceView[] samplingViews = Array.Empty<ShaderResourceView>();
        private Texture2D[] samplingTextures = Array.Empty<Texture2D>();
        private readonly List<ParticleParameter> samplingParameters = new List<ParticleParameter>();
        private UnorderedAccessView eventOutput, cursorOutput;
        private readonly byte[] countBytes = new byte[20];
        private readonly byte[] cursorBytes = new byte[48], spawnBytes = new byte[16], planningBytes = new byte[32];
        private readonly ShaderResourceView[] eventInputs = new ShaderResourceView[4];
        private bool hasEventCounter;
        private int sourceSlot = -1;
        private uint eventStamp, sourceSlotMap = uint.MaxValue;
        private long inputRevision = -1;
        private float currentRate, currentBurst;
        private ModuleBuffer stripLinks;
        private ParticleParameter resolvedRate, resolvedBurst;
        private uint pendingSpawnChildren;
        private float pendingSpawnPhase;

        private void InitializeEvents()
        {
            this.currentRate = this.Description.BurstRate;
            this.currentBurst = this.Description.BurstCount;
            if (this.Description.Events.Count > 4 || this.Description.SourceEvents.Count > 4)
            {
                throw new NotSupportedException("Particle event regions exceed the four-slot ABI: " + this.Description.Name);
            }
            int count = 0;
            for (int i = 0; i < this.Description.Events.Count; i++)
            {
                this.eventBases[i] = count;
                this.eventCaps[i] = EventCapacity(this.ParticleCount, this.Description.Events[i].MaxEventsPerSource);
                count = checked(count + this.eventCaps[i]);
            }
            if (count > 0 || this.Description.UpdateProgram?.StructuredBuffers.ContainsKey("u3") == true)
            {
                this.eventBuffer = this.MakeBuffer(new byte[checked(Math.Max(1, count) * 44)], BindFlags.ShaderResource | BindFlags.UnorderedAccess, 44);
                this.eventView = this.Own(new ShaderResourceView(this.device, this.eventBuffer));
                this.eventOutput = this.Own(new UnorderedAccessView(this.device, this.eventBuffer));
            }
            if (this.hasEventCounter)
            {
                this.eventCountsView = this.Own(new ShaderResourceView(this.device, this.state));
            }
            this.cursorBuffer = this.MakeBuffer(this.cursorBytes, BindFlags.ShaderResource | BindFlags.UnorderedAccess, 48);
            this.cursorOutput = this.Own(new UnorderedAccessView(this.device, this.cursorBuffer));
            this.cursorView = this.Own(new ShaderResourceView(this.device, this.cursorBuffer));
        }

        private static int EventCapacity(int particleCount, int eventsPerSource)
        {
            int required = checked(particleCount * Math.Max(1, eventsPerSource));
            if (required <= 0)
            {
                return 0;
            }
            int capacity = 1;
            while (capacity < required)
            {
                capacity = checked(capacity * 2);
            }
            return capacity;
        }

        internal void ConfigureSource(ParticleComputeEmitter source)
        {
            this.Source = source;
            this.eventInputs[0] = source?.eventView;
            this.eventInputs[1] = source?.lifeSrv;
            this.eventInputs[2] = source?.eventCountsView;
            this.eventInputs[3] = this.cursorView;
            this.sourceSlotMap = uint.MaxValue;
            for (int local = 0; local < this.Description.SourceEvents.Count; local++)
            {
                int slot = source?.Description.Events.FindIndex(region => region.Name == this.Description.SourceEvents[local]) ?? -1;
                if (slot < 0)
                {
                    throw new NotSupportedException("Unresolved particle source event '" + this.Description.SourceEvents[local] + "': " + this.Description.Name);
                }
                this.sourceSlotMap = (this.sourceSlotMap & ~(255u << (local * 8))) | ((uint)slot << (local * 8));
                this.sourceBases[local] = source.eventBases[slot];
                this.sourceCaps[local] = source.eventCaps[slot];
                if (local == this.Description.SpawnSourceEvent)
                {
                    this.sourceSlot = slot;
                }
            }
            foreach (var definition in this.Description.ModuleBuffers)
            {
                if (definition.Slot < 4 || definition.Slot > 7 || definition.Stride <= 0)
                {
                    throw new NotSupportedException("Unsupported particle module buffer: " + definition.Name);
                }
                int count = definition.FixedCount > 0 ? definition.FixedCount : definition.Sizing == 1
                    ? source?.ParticleCount ?? this.ParticleCount : this.ParticleCount;
                int stride = checked(definition.Stride * 4);
                var bytes = new byte[checked(Math.Max(1, count) * stride)];
                for (int offset = 0; offset < bytes.Length; offset += 4)
                {
                    Put(bytes, offset, unchecked((uint)definition.InitialValue));
                }
                var buffer = this.MakeBuffer(bytes, BindFlags.UnorderedAccess | BindFlags.ShaderResource, stride);
                var entry = new ModuleBuffer
                {
                    Definition = definition, Buffer = buffer, Initial = bytes,
                    Uav = this.Own(new UnorderedAccessView(this.device, buffer))
                };
                this.moduleBuffers.Add(entry);
                if (definition.Name == "strip_link")
                {
                    entry.Staging = this.CreateReadback(bytes.Length);
                    entry.Bytes = new byte[bytes.Length];
                    this.stripLinks = entry;
                }
            }
        }

        private void RefreshInputs()
        {
            float t = this.Description.EmitterLifeTime > 0 ? (float)(this.Time / this.Description.EmitterLifeTime) : 0;
            t = this.Description.Loop ? t - (float)Math.Floor(t) : MathHelper.Clamp(t, 0, 1);
            if (this.inputRevision != this.inputs.Revision)
            {
                this.resolvedRate = this.Description.BurstRateParameter?.Resolve(this.inputs);
                this.resolvedBurst = this.Description.BurstCountParameter?.Resolve(this.inputs);
                var packed = new ParticleComputeParameters(this.Description, this.inputs);
                this.Upload(this.parameters, Encode(packed.Constants.ToArray()));
                this.inputRevision = this.inputs.Revision;
            }
            this.currentRate = Math.Max(0, this.resolvedRate?.Sample(t, this.seed).X ?? this.Description.BurstRate);
            this.currentBurst = Math.Max(0, this.resolvedBurst?.Sample(t, this.seed).X ?? this.Description.BurstCount);
            foreach (var parameter in this.samplingParameters)
            {
                int slot = parameter.TextureSlot;
                var texture = parameter.Texture ?? this.inputs.Texture(parameter.TextureKey);
                if (texture != this.samplingTextures[slot])
                {
                    this.samplingViews[slot]?.Dispose();
                    this.samplingViews[slot] = null;
                    this.samplingTextures[slot] = texture;
                    this.samplingViews[slot] = texture == null ? null : new ShaderResourceView(this.device, texture.GetTexture());
                }
            }
        }

        private void ScheduleVersion2Births(float dt, bool active)
        {
            bool emitting = active && (this.Description.Loop || this.Description.EmitterLifeTime <= 0 || this.Time <= this.Description.EmitterLifeTime);
            uint groups = 0;
            float phase = 0;
            uint perGroup = this.currentBurst > 0 ? (uint)Math.Max(1, Math.Min(uint.MaxValue, Math.Floor(this.currentBurst))) : 0;
            if (!this.emissionStarted)
            {
                this.pendingBirths = this.currentRate > 0 ? 1 : 0;
                this.emissionStarted = true;
            }
            if (emitting)
            {
                double burstFactor = perGroup > 0 ? this.currentBurst / perGroup : 0;
                this.pendingBirths += Math.Max(0, this.IntegratedRate(this.Time - dt, this.Time)) * burstFactor;
                groups = (uint)Math.Min(uint.MaxValue, Math.Floor(this.pendingBirths));
                this.pendingBirths -= groups;
                if (groups > 0 && this.currentRate > 0 && burstFactor > 0)
                {
                    phase = (float)Math.Min(dt, Math.Max(0, this.pendingBirths / (this.currentRate * burstFactor)));
                }
            }
            uint distanceGroups = 0;
            if (emitting && this.Description.BurstOverDistance > 0)
            {
                var position = new Vector2(this.Transform.M41, this.Transform.M42);
                if (this.hasEmissionPosition)
                {
                    this.pendingDistance += Vector2.Distance(position, this.emissionPosition);
                    distanceGroups = (uint)Math.Min(uint.MaxValue, Math.Floor(this.pendingDistance / this.Description.BurstOverDistance));
                    this.pendingDistance -= distanceGroups * this.Description.BurstOverDistance;
                }
                this.emissionPosition = position;
                this.hasEmissionPosition = true;
            }
            else
            {
                this.hasEmissionPosition = false;
            }
            Put(this.planningBytes, 0, (uint)this.ParticleCount);
            Put(this.planningBytes, 4, groups);
            Put(this.planningBytes, 8, distanceGroups);
            Put(this.planningBytes, 12, perGroup);
            Put(this.planningBytes, 16, unchecked((uint)this.sourceSlot));
            Put(this.planningBytes, 20, (uint)(this.sourceSlot >= 0 ? this.Source.eventCaps[this.sourceSlot] : 0));
            Put(this.planningBytes, 24, emitting ? 1u : 0u);
            Put(this.planningBytes, 28, this.currentRate);
            this.Upload(this.planningSettings, this.planningBytes);
            this.pendingSpawnChildren = perGroup;
            this.pendingSpawnPhase = phase;
        }

        private void MarkSpawned()
        {
            if (this.Description.ShaderStructVersion != 2)
            {
                return;
            }
            var stage = this.context.ComputeShader;
            stage.Set(this.planSpawn);
            stage.SetConstantBuffer(1, this.planningSettings);
            stage.SetShaderResource(12, this.Source?.eventCountsView);
            stage.SetUnorderedAccessView(1, this.cursorOutput);
            this.context.Dispatch(1, 1, 1);
            stage.SetUnorderedAccessView(1, null);
            if (this.ParticleCount == 0)
            {
                return;
            }
            Put(this.spawnBytes, 0, (uint)this.ParticleCount);
            Put(this.spawnBytes, 4, this.pendingSpawnChildren);
            Put(this.spawnBytes, 8, (float)this.Time);
            Put(this.spawnBytes, 12, this.pendingSpawnPhase);
            this.Upload(this.spawnSettings, this.spawnBytes);
            this.context.ComputeShader.Set(this.spawn);
            this.context.ComputeShader.SetConstantBuffer(0, this.spawnSettings);
            this.context.ComputeShader.SetShaderResource(13, this.cursorView);
            this.context.ComputeShader.SetUnorderedAccessView(0, this.lifeUav);
            this.context.Dispatch((this.ParticleCount + 255) / 256, 1, 1);
        }

        private bool emissionStarted;
        private bool hasEmissionPosition;
        private Vector2 emissionPosition;
        private double pendingDistance;

        private double IntegratedRate(double begin, double end)
        {
            var rate = this.resolvedRate;
            if (rate == null)
            {
                return (end - begin) * this.Description.BurstRate;
            }
            double duration = this.Description.EmitterLifeTime;
            if (duration <= 0)
            {
                return (end - begin) * this.currentRate;
            }
            double a = begin / duration, b = end / duration;
            if (!this.Description.Loop)
            {
                double integral = rate.Integrate((float)Math.Min(a, 1), (float)Math.Min(b, 1), this.seed);
                return duration * integral + Math.Max(0, b - Math.Max(a, 1)) * duration * rate.Sample(1, this.seed).X;
            }
            double cycleA = Math.Floor(a), cycleB = Math.Floor(b);
            if (cycleA == cycleB)
            {
                return duration * rate.Integrate((float)(a - cycleA), (float)(b - cycleB), this.seed);
            }
            return duration * (rate.Integrate((float)(a - cycleA), 1, this.seed)
                + (cycleB - cycleA - 1) * rate.Integrate(0, 1, this.seed) + rate.Integrate(0, (float)(b - cycleB), this.seed));
        }

        private void PrepareEvents()
        {
            if (this.hasEventCounter)
            {
                Array.Clear(this.countBytes, 0, this.countBytes.Length);
                Put(this.countBytes, 16, ++this.eventStamp);
                this.Upload(this.state, this.countBytes);
            }
        }

        private void BindEvents()
        {
            var stage = this.context.ComputeShader;
            stage.SetShaderResources(10, this.eventInputs);
            if (this.eventOutput != null)
            {
                stage.SetUnorderedAccessView(3, this.eventOutput);
            }
            foreach (var buffer in this.moduleBuffers)
            {
                stage.SetUnorderedAccessView(buffer.Definition.Slot, buffer.Uav);
            }
        }

        private void WriteEventConstants(float[] values)
        {
            values[12] = AsFloat((uint)(this.sourceSlot < 0 ? 0 : this.Source.eventBases[this.sourceSlot]));
            values[13] = AsFloat((uint)(this.Source?.ParticleCount ?? 0));
            values[14] = AsFloat(this.sourceSlotMap);
            for (int i = 0; i < 4; i++)
            {
                values[16 + i] = AsFloat((uint)this.eventBases[i]);
                values[20 + i] = AsFloat((uint)this.eventCaps[i]);
                values[24 + i] = AsFloat((uint)this.sourceBases[i]);
                values[28 + i] = AsFloat((uint)this.sourceCaps[i]);
            }
        }

        private void ResetEvents()
        {
            this.emissionStarted = false;
            this.hasEmissionPosition = false;
            this.pendingDistance = 0;
            this.eventStamp = 0;
            this.drawStartSlot = 0;
            Array.Clear(this.countBytes, 0, this.countBytes.Length);
            Array.Clear(this.cursorBytes, 0, this.cursorBytes.Length);
            this.Upload(this.cursorBuffer, this.cursorBytes);
            foreach (var buffer in this.moduleBuffers)
            {
                this.Upload(buffer.Buffer, buffer.Initial);
            }
        }

        internal byte[] StripLinks()
        {
            var buffer = this.stripLinks;
            if (buffer == null)
            {
                return null;
            }
            if (buffer.Revision != this.revision)
            {
                this.QueueStripLinks();
                this.MapReadback(buffer.Staging, buffer.Bytes);
                buffer.Revision = this.revision;
            }
            return buffer.Bytes;
        }

        private void QueueStripLinks()
        {
            var buffer = this.stripLinks;
            if (buffer != null && buffer.CopyRevision != this.revision)
            {
                this.context.CopyResource(buffer.Buffer, buffer.Staging);
                buffer.CopyRevision = this.revision;
            }
        }

        private sealed class ModuleBuffer
        {
            internal ParticleModuleBuffer Definition;
            internal Buffer Buffer, Staging;
            internal UnorderedAccessView Uav;
            internal byte[] Initial, Bytes;
            internal long Revision = -1;
            internal long CopyRevision = -1;
        }
    }
}
