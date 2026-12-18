using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using WzComparerR2.Rendering;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Matrix = Microsoft.Xna.Framework.Matrix;
using Sampler = SharpDX.Direct3D11.SamplerState;
using NativeTexture = SharpDX.Direct3D11.Texture2D;
using Texture2D = Microsoft.Xna.Framework.Graphics.Texture2D;

namespace WzComparerR2.MapRender.Particles
{
    internal struct ParticleDrawRecord
    {
        internal Vector2 Position, Size;
        internal float Rotation, Frame;
        internal uint Color, Id;
    }

    // Original CS5 instructions execute on the shared D3D11 device. Readback only bridges to SpriteBatch.
    internal sealed partial class ParticleComputeEmitter : IDisposable
    {
        internal readonly ParticleDesc1 Description;
        internal Matrix Transform = Matrix.Identity;
        internal bool LocalSpace;
        internal bool IsTrail => this.Description is ParticleDesc2;
        internal bool Active;
        internal int ParticleCount { get; }
        internal double Time { get; private set; }
        private readonly Device device;
        private readonly DeviceContext context;
        private readonly List<IDisposable> owned = new List<IDisposable>();
        private readonly List<Output> outputs = new List<Output>();
        private readonly Buffer life, simulation, state, world, settings, parameters;
        private readonly UnorderedAccessView lifeUav, simUav, stateUav;
        private readonly ShaderResourceView lifeSrv, simSrv, curves, externalTexture;
        private readonly Sampler sampler;
        private readonly ComputeShader update;
        private readonly ComputeShader spawn;
        private readonly ComputeShader planSpawn;
        private readonly Buffer spawnSettings;
        private readonly Buffer planningSettings;
        private readonly float[] worldData = new float[16], settingsData = new float[32];
        private readonly byte[] worldBytes = new byte[64], settingsBytes = new byte[128];
        private readonly Buffer[] constantBuffers;
        private readonly ShaderResourceView[] outputInputs;
        private readonly UnorderedAccessView[] updateOutputs;
        private readonly int lifeStride, simStride;
        private readonly float seed;
        private readonly int capacity;
        private Buffer lifeReadback;
        private byte[] lifeReadbackBytes;
        private float[] sourceEndTimes;
        private double pendingBirths;
        private double stepAccumulator;
        private bool disposed, started;
        private long revision;
        private long sourceTimesRevision = -1;
        internal long Revision => this.revision;
        internal DeviceContext Context => this.context;

        internal ParticleComputeEmitter(ParticleDesc1 description, GraphicsDevice graphics, IRandom random, ParticleInputs inputs = null, int? particleCount = null)
            : this(description, graphics._d3dDevice(), graphics._d3dContext(), random, inputs, particleCount)
        {
        }

        internal ParticleComputeEmitter(ParticleDesc1 description, Device device, DeviceContext context, IRandom random, ParticleInputs inputs = null, int? particleCount = null)
        {
            this.Description = description;
            this.inputs = inputs ?? new ParticleInputs();
            this.device = device;
            this.context = context;
            this.seed = random.NextVar(10000f, 10000f);
            this.ParticleCount = particleCount ?? description.MaxParticleCount;
            this.capacity = checked(this.ParticleCount + 1);
            if ((int)this.device.FeatureLevel < 0xb000)
            {
                throw new NotSupportedException("Particle CS5 needs Direct3D feature level 11.0.");
            }
            try
            {
                if (this.IsTrail)
                {
                    var program = description.Materials[0].OutputProgram ?? throw new NotSupportedException("Missing trail output_cs5_bin: " + description.Name);
                    this.lifeStride = Stride(program, "t0");
                    this.simStride = 4;
                }
                else
                {
                    var program = description.UpdateProgram ?? throw new NotSupportedException("Missing update_cs5_bin: " + description.Name);
                    this.lifeStride = Stride(program, "u0");
                    this.simStride = Stride(program, "u1");
                    this.update = this.Own(new ComputeShader(this.device, program.Bytecode));
                }
                int expectedLifeStride = this.Description.ShaderStructVersion == 2 ? 44 : this.IsTrail ? 32 : 8;
                if (this.lifeStride != expectedLifeStride)
                {
                    throw new NotSupportedException("Particle shader_struct_version " + description.ShaderStructVersion
                        + " expects input stride " + expectedLifeStride + ", got " + this.lifeStride + ": " + description.Name);
                }
                var packed = new ParticleComputeParameters(description, this.inputs);
                int textureSlots = description.TextureSlotCount ?? 0;
                foreach (var parameter in packed.Textures)
                {
                    if (parameter.TextureSlot < 0 || (description.TextureSlotCount.HasValue && parameter.TextureSlot >= textureSlots))
                    {
                        throw new NotSupportedException("Particle texture_slot exceeds texture_slot_count: " + description.Name);
                    }
                    textureSlots = Math.Max(textureSlots, checked(parameter.TextureSlot + 1));
                    this.samplingParameters.Add(parameter);
                }
                if (textureSlots < 0 || textureSlots > 5)
                {
                    throw new NotSupportedException("Particle texture slots overlap event resources: " + description.Name);
                }
                this.samplingViews = new ShaderResourceView[textureSlots];
                this.samplingTextures = new Texture2D[textureSlots];
                this.world = this.MakeBuffer(new byte[64], BindFlags.ConstantBuffer);
                this.settings = this.MakeBuffer(new byte[128], BindFlags.ConstantBuffer);
                this.parameters = this.MakeBuffer(Encode(packed.Constants.ToArray()), BindFlags.ConstantBuffer);
                this.life = this.MakeBuffer(this.InitialLife(), BindFlags.ShaderResource | BindFlags.UnorderedAccess, this.lifeStride);
                this.simulation = this.MakeBuffer(new byte[checked(this.capacity * this.simStride)], BindFlags.ShaderResource | BindFlags.UnorderedAccess, this.simStride);
                this.hasEventCounter = description.UpdateProgram != null && description.UpdateProgram.StructuredBuffers.TryGetValue("u2", out int counterStride) && counterStride == 4;
                this.state = this.MakeBuffer(new byte[this.hasEventCounter ? 20 : 8], BindFlags.UnorderedAccess | BindFlags.ShaderResource, this.hasEventCounter ? 4 : 8);
                this.lifeUav = this.Own(new UnorderedAccessView(this.device, this.life));
                this.simUav = this.Own(new UnorderedAccessView(this.device, this.simulation));
                this.stateUav = this.Own(new UnorderedAccessView(this.device, this.state));
                this.lifeSrv = this.Own(new ShaderResourceView(this.device, this.life));
                this.simSrv = this.Own(new ShaderResourceView(this.device, this.simulation));
                this.constantBuffers = new[] { this.world, this.settings, this.parameters };
                this.outputInputs = new[] { this.lifeSrv, this.simSrv };
                this.updateOutputs = new[] { this.lifeUav, this.simUav, this.stateUav };
                if (this.Description.ShaderStructVersion == 2 && !this.IsTrail)
                {
                    using (var stream = typeof(ParticleComputeEmitter).Assembly.GetManifestResourceStream("WzComparerR2.MapRender.Effects.Resources.Native.ParticleSpawn.cso"))
                    using (var reader = new BinaryReader(stream ?? throw new InvalidOperationException("Missing ParticleSpawn.cso.")))
                    {
                        this.spawn = this.Own(new ComputeShader(this.device, reader.ReadBytes((int)stream.Length)));
                    }
                    using (var stream = typeof(ParticleComputeEmitter).Assembly.GetManifestResourceStream("WzComparerR2.MapRender.Effects.Resources.Native.ParticleSpawnPlan.cso"))
                    using (var reader = new BinaryReader(stream ?? throw new InvalidOperationException("Missing ParticleSpawnPlan.cso.")))
                    {
                        this.planSpawn = this.Own(new ComputeShader(this.device, reader.ReadBytes((int)stream.Length)));
                    }
                    this.spawnSettings = this.MakeBuffer(new byte[16], BindFlags.ConstantBuffer);
                    this.planningSettings = this.MakeBuffer(new byte[32], BindFlags.ConstantBuffer);
                }
                var curveValues = new Vector4[ParticleComputeParameters.Resolution * packed.CurveRows];
                for (int i = 0; i < packed.Curves.Count; i++)
                {
                    Array.Copy(packed.Curves[i], 0, curveValues, i * ParticleComputeParameters.Resolution, ParticleComputeParameters.Resolution);
                }
                var curveBytes = Encode(curveValues);
                var handle = GCHandle.Alloc(curveBytes, GCHandleType.Pinned);
                try
                {
                    var texture = this.Own(new NativeTexture(this.device, new Texture2DDescription
                    {
                        Width = ParticleComputeParameters.Resolution, Height = packed.CurveRows, MipLevels = 1, ArraySize = 1,
                        Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource
                    }, new SharpDX.DataRectangle(handle.AddrOfPinnedObject(), ParticleComputeParameters.Resolution * 16)));
                    this.curves = this.Own(new ShaderResourceView(this.device, texture));
                }
                finally
                {
                    handle.Free();
                }
                var whiteBytes = new byte[] { 255, 255, 255, 255 };
                var whiteHandle = GCHandle.Alloc(whiteBytes, GCHandleType.Pinned);
                try
                {
                    var texture = this.Own(new NativeTexture(this.device, new Texture2DDescription
                    {
                        Width = 1, Height = 1, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource
                    }, new SharpDX.DataRectangle(whiteHandle.AddrOfPinnedObject(), 4)));
                    this.externalTexture = this.Own(new ShaderResourceView(this.device, texture));
                }
                finally
                {
                    whiteHandle.Free();
                }
                if (description.UpdateProgram?.Assembly.Contains(" t5") == true && description.Initializers.Count == 0)
                {
                    System.Diagnostics.Trace.TraceWarning("Particle '{0}': actor sampling texture is unavailable; t5 uses opaque white.", description.Name);
                }
                this.sampler = this.Own(new Sampler(this.device, new SamplerStateDescription
                {
                    Filter = Filter.MinMagMipLinear, AddressU = SharpDX.Direct3D11.TextureAddressMode.Clamp,
                    AddressV = SharpDX.Direct3D11.TextureAddressMode.Clamp, AddressW = SharpDX.Direct3D11.TextureAddressMode.Clamp,
                    MaximumLod = float.MaxValue, MaximumAnisotropy = 1, ComparisonFunction = Comparison.Never
                }));
                this.InitializeEvents();
                foreach (var material in description.Materials)
                {
                    var program = material.OutputProgram ?? throw new NotSupportedException("Missing output_cs5_bin: " + description.Name);
                    int stride = Stride(program, "u0");
                    int expectedOutputStride = this.Description.ShaderStructVersion == 2 ? 44 : 32;
                    if (stride != expectedOutputStride)
                    {
                        throw new NotSupportedException("Particle shader_struct_version " + description.ShaderStructVersion
                            + " expects output stride " + expectedOutputStride + ", got " + stride + ": " + description.Name);
                    }
                    int inputStride = Stride(program, this.Description.ShaderStructVersion == 2 || this.IsTrail ? "t0" : "t1");
                    if (inputStride != (this.Description.ShaderStructVersion == 2 || this.IsTrail ? this.lifeStride : this.simStride))
                    {
                        throw new NotSupportedException("Particle update/output layouts disagree: " + description.Name);
                    }
                    var buffer = this.MakeBuffer(new byte[checked(this.capacity * stride)], BindFlags.UnorderedAccess, stride);
                    this.outputs.Add(new Output
                    {
                        Program = program, Shader = this.Own(new ComputeShader(this.device, program.Bytecode)), Buffer = buffer,
                        Uav = this.Own(new UnorderedAccessView(this.device, buffer)), Stride = stride,
                        Readback = this.CreateReadback(this.capacity * stride),
                        ReadbackBytes = new byte[this.capacity * stride],
                        Records = new ParticleDrawRecord[this.ParticleCount]
                    });
                }
            }
            catch
            {
                this.Dispose();
                throw;
            }
        }

        private static int Stride(ParticleProgramInfo program, string binding)
        {
            if (program.Profile != "cs_5_0" || program.ThreadsPerGroup <= 0 || !program.StructuredBuffers.TryGetValue(binding, out int stride))
            {
                throw new NotSupportedException("Unsupported CS5 resource binding: " + binding);
            }
            return stride;
        }

        private byte[] InitialLife()
        {
            var bytes = new byte[checked(this.capacity * this.lifeStride)];
            if (!this.IsTrail && this.Description.ShaderStructVersion != 2)
            {
                for (int i = 0; i < this.ParticleCount; i++)
                {
                    float birth = this.Description.BurstRate > 0 && this.Description.BurstCount > 0
                        ? -(float)(Math.Floor(i / this.Description.BurstCount) / this.Description.BurstRate) : -float.MaxValue;
                    Put(bytes, i * this.lifeStride, birth);
                }
            }
            return bytes;
        }

        internal void Reset()
        {
            this.Time = this.pendingBirths = 0;
            this.stepAccumulator = 0;
            this.ResetEvents();
            this.started = false;
            this.Upload(this.life, this.InitialLife());
            this.Upload(this.simulation, new byte[this.capacity * this.simStride]);
            this.Upload(this.state, new byte[this.hasEventCounter ? 20 : 8]);
            this.revision++;
        }

        internal void Step(float dt, bool active, bool prewarm = false)
        {
            this.Active = active;
            if (this.IsTrail || !this.PrepareStep(ref dt, active, prewarm))
            {
                return;
            }
            this.Time += dt;
            this.RefreshInputs();
            if (this.Description.ShaderStructVersion == 2)
            {
                this.ScheduleVersion2Births(dt, active);
            }
            this.PrepareEvents();
            this.BindConstants(dt, active);
            using (new ComputeScope(this.context))
            {
                this.MarkSpawned();
                this.Bind();
                this.context.ComputeShader.Set(this.update);
                this.context.ComputeShader.SetUnorderedAccessViews(0, this.updateOutputs);
                this.BindEvents();
                this.Dispatch(this.Description.UpdateProgram);
            }
            this.revision++;
        }

        internal bool PrepareStep(ref float dt, bool active, bool prewarm)
        {
            if (dt <= 0 || (!this.started && !active))
            {
                return false;
            }
            bool initial = !this.started;
            this.started |= active;
            if (!prewarm && this.Description.DesignedFps > 0)
            {
                float step = 1 / this.Description.DesignedFps;
                this.stepAccumulator += dt;
                if (this.stepAccumulator < step)
                {
                    dt = 0;
                    return initial;
                }
                this.stepAccumulator %= step;
                dt = step;
            }
            return true;
        }

        internal void SetTrailInput(byte[] records, float dt)
        {
            this.Time += dt;
            this.RefreshInputs();
            this.Upload(this.life, records);
            this.BindConstants(dt, this.Active);
            this.revision++;
        }

        internal int TrailInputStride => this.lifeStride;

        internal List<ParticleVertex> Geometry(int index, uint[] connections)
        {
            var output = this.outputs[index];
            if (output.Geometry == null)
            {
                output.Geometry = new ParticleGeometry.Workspace();
            }
            if (output.GeometryRevision != this.revision)
            {
                ParticleGeometry.BuildInto(output.Geometry, this, this.DrawRecords(index), this.Description.Materials[index], connections);
                output.GeometryRevision = this.revision;
            }
            return output.Geometry.Mesh;
        }

        internal void PrepareGeometry(int index)
        {
            if (this.outputs[index].GeometryRevision != this.revision)
            {
                this.QueueOutput(index);
                if (this.Description.Materials[index].RendererName == "strip")
                {
                    this.QueueStripLinks();
                }
            }
        }

        private void QueueOutput(int index)
        {
            var stage = this.outputs[index];
            if (stage.Revision == this.revision || stage.CopyRevision == this.revision)
            {
                return;
            }
            using (new ComputeScope(this.context))
            {
                this.Bind();
                this.context.ComputeShader.Set(stage.Shader);
                this.context.ComputeShader.SetShaderResources(0, this.outputInputs);
                this.context.ComputeShader.SetUnorderedAccessView(0, stage.Uav);
                this.Dispatch(stage.Program);
            }
            this.context.CopyResource(stage.Buffer, stage.Readback);
            stage.CopyRevision = this.revision;
        }

        internal ParticleDrawRecord[] DrawRecords(int index)
        {
            var stage = this.outputs[index];
            if (stage.Revision == this.revision && stage.Records != null)
            {
                this.drawStartSlot = stage.DrawStartSlot;
                return stage.Records;
            }
            this.QueueOutput(index);
            var data = stage.ReadbackBytes;
            var records = stage.Records;
            this.MapReadback(stage.Readback, data);
            bool found = false;
            uint newestId = 0;
            int nextSlot = 0;
            for (int i = 0; i < records.Length; i++)
            {
                int start = i * stage.Stride;
                int position = start + (stage.Stride == 44 ? 16 : 0);
                records[i] = new ParticleDrawRecord
                {
                    Position = new Vector2(BitConverter.ToSingle(data, position), BitConverter.ToSingle(data, position + 4)),
                    Size = new Vector2(BitConverter.ToSingle(data, position + 8), BitConverter.ToSingle(data, position + 12)),
                    Rotation = BitConverter.ToSingle(data, position + 16), Frame = BitConverter.ToSingle(data, position + 20),
                    Color = BitConverter.ToUInt32(data, position + 24),
                    Id = BitConverter.ToUInt32(data, stage.Stride == 44 ? start + 12 : start + 28)
                };
                if (this.Description.ShaderStructVersion == 2 && !this.IsTrail && records[i].Size.X != 0
                    && (!found || unchecked((int)(records[i].Id - newestId)) > 0))
                {
                    found = true;
                    newestId = records[i].Id;
                    nextSlot = (i + 1) % records.Length;
                }
            }
            this.drawStartSlot = stage.DrawStartSlot = nextSlot;
            stage.Revision = this.revision;
            return records;
        }

        internal float[] SourceEndTimes()
        {
            if (this.sourceTimesRevision == this.revision && this.sourceEndTimes != null)
            {
                return this.sourceEndTimes;
            }
            if (this.sourceEndTimes == null)
            {
                this.sourceEndTimes = new float[this.ParticleCount];
            }
            var output = this.outputs[0];
            bool useOutput = !this.IsTrail && output.Stride == 44 && output.Revision == this.revision;
            if (!useOutput)
            {
                this.EnsureLifeReadback();
                this.Read(this.life, this.lifeReadback, this.lifeReadbackBytes);
            }
            var bytes = useOutput ? output.ReadbackBytes : this.lifeReadbackBytes;
            int stride = useOutput ? output.Stride : this.lifeStride;
            var times = this.sourceEndTimes;
            for (int i = 0; i < times.Length; i++)
            {
                times[i] = BitConverter.ToSingle(bytes, i * stride);
            }
            this.sourceTimesRevision = this.revision;
            return times;
        }

        private void Dispatch(ParticleProgramInfo program)
        {
            int count = this.ParticleCount;
            if (count > 0)
            {
                this.context.Dispatch((count + program.ThreadsPerGroup - 1) / program.ThreadsPerGroup, 1, 1);
            }
        }

        private void BindConstants(float dt, bool active)
        {
            var m = this.LocalSpace ? Matrix.Identity : this.Transform;
            var worldData = this.worldData;
            worldData[0] = m.M11; worldData[1] = m.M21; worldData[3] = m.M41;
            worldData[4] = m.M12; worldData[5] = m.M22; worldData[7] = m.M42;
            worldData[10] = worldData[15] = 1;
            System.Buffer.BlockCopy(worldData, 0, this.worldBytes, 0, this.worldBytes.Length);
            this.Upload(this.world, this.worldBytes);
            var settingsData = this.settingsData;
            settingsData[2] = (float)this.Time; settingsData[3] = dt;
            settingsData[4] = AsFloat((uint)this.ParticleCount);
            settingsData[5] = this.Description.EmitterLifeTime > 0 ? this.Description.EmitterLifeTime : float.MaxValue;
            settingsData[6] = this.currentRate; settingsData[7] = this.currentBurst;
            settingsData[8] = this.Description.Loop ? 1 : 0; settingsData[9] = this.seed; settingsData[10] = active ? 1 : 0;
            settingsData[11] = this.Description.BurstOverDistance;
            this.WriteEventConstants(settingsData);
            System.Buffer.BlockCopy(settingsData, 0, this.settingsBytes, 0, this.settingsBytes.Length);
            this.Upload(this.settings, this.settingsBytes);
        }

        private void Bind()
        {
            this.context.ComputeShader.SetConstantBuffers(0, this.constantBuffers);
            this.context.ComputeShader.SetShaderResource(4, this.curves);
            this.context.ComputeShader.SetSampler(4, this.sampler);
            this.context.ComputeShader.SetShaderResource(5, this.externalTexture);
            this.context.ComputeShader.SetSampler(5, this.sampler);
            for (int slot = 0; slot < this.samplingViews.Length; slot++)
            {
                this.context.ComputeShader.SetShaderResource(5 + slot, this.samplingViews[slot] ?? this.externalTexture);
                this.context.ComputeShader.SetSampler(5 + slot, this.sampler);
            }
        }

        internal static unsafe void Put(byte[] bytes, int offset, float value)
        {
            fixed (byte* pointer = &bytes[offset])
            {
                *(float*)pointer = value;
            }
        }

        internal static unsafe void Put(byte[] bytes, int offset, uint value)
        {
            fixed (byte* pointer = &bytes[offset])
            {
                *(uint*)pointer = value;
            }
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct ScalarBits
        {
            [FieldOffset(0)] internal uint Integer;
            [FieldOffset(0)] internal float Float;
        }

        private static float AsFloat(uint value) => new ScalarBits { Integer = value }.Float;

        private static byte[] Encode<T>(T[] values) where T : struct
        {
            var bytes = new byte[checked(values.Length * Marshal.SizeOf(typeof(T)))];
            var handle = GCHandle.Alloc(values, GCHandleType.Pinned);
            try
            {
                Marshal.Copy(handle.AddrOfPinnedObject(), bytes, 0, bytes.Length);
            }
            finally
            {
                handle.Free();
            }
            return bytes;
        }

        private void Upload(Buffer buffer, byte[] bytes)
        {
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                this.context.UpdateSubresource(new SharpDX.DataBox(handle.AddrOfPinnedObject(), 0, 0), buffer, 0);
            }
            finally
            {
                handle.Free();
            }
        }

        private Buffer MakeBuffer(byte[] bytes, BindFlags flags, int stride = 0)
        {
            var buffer = this.Own(new Buffer(this.device, new BufferDescription
            {
                SizeInBytes = bytes.Length, Usage = ResourceUsage.Default, BindFlags = flags, StructureByteStride = stride,
                OptionFlags = stride == 0 ? ResourceOptionFlags.None : ResourceOptionFlags.BufferStructured
            }));
            this.Upload(buffer, bytes);
            return buffer;
        }

        private Buffer CreateReadback(int size) => this.Own(new Buffer(this.device, new BufferDescription { SizeInBytes = size, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }));

        private void EnsureLifeReadback()
        {
            if (this.lifeReadback == null)
            {
                this.lifeReadback = this.CreateReadback(this.capacity * this.lifeStride);
                this.lifeReadbackBytes = new byte[this.capacity * this.lifeStride];
            }
        }

        private void Read(Buffer source, Buffer staging, byte[] destination)
        {
            this.context.CopyResource(source, staging);
            this.MapReadback(staging, destination);
        }

        private void MapReadback(Buffer staging, byte[] destination)
        {
            var mapped = this.context.MapSubresource(staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            try
            {
                Marshal.Copy(mapped.DataPointer, destination, 0, destination.Length);
            }
            finally
            {
                this.context.UnmapSubresource(staging, 0);
            }
        }

        private T Own<T>(T resource) where T : IDisposable
        {
            this.owned.Add(resource);
            return resource;
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }
            this.disposed = true;
            foreach (var view in this.samplingViews)
            {
                view?.Dispose();
            }
            for (int i = this.owned.Count - 1; i >= 0; i--)
            {
                this.owned[i].Dispose();
            }
            this.owned.Clear();
            this.outputs.Clear();
            this.lifeReadbackBytes = null;
            this.sourceEndTimes = null;
        }

        private sealed class Output
        {
            internal ParticleProgramInfo Program;
            internal ComputeShader Shader;
            internal Buffer Buffer, Readback;
            internal UnorderedAccessView Uav;
            internal int Stride;
            internal long Revision = -1;
            internal byte[] ReadbackBytes;
            internal ParticleDrawRecord[] Records;
            internal ParticleGeometry.Workspace Geometry;
            internal long GeometryRevision = -1;
            internal long CopyRevision = -1;
            internal int DrawStartSlot;
        }

        internal struct ComputeScope : IDisposable
        {
            [ThreadStatic] private static DeviceContext activeContext;
            [ThreadStatic] private static int activeDepth;
            private static readonly ShaderResourceView[] emptyViews = new ShaderResourceView[14];
            private static readonly UnorderedAccessView[] emptyOutputs = new UnorderedAccessView[8];
            private readonly DeviceContext context, previousContext;
            private readonly int previousDepth;
            private readonly bool captured;
            private readonly ComputeShader shader;
            private readonly Buffer[] buffers;
            private readonly ShaderResourceView[] views;
            private readonly UnorderedAccessView[] outputs;
            private readonly Sampler[] samplers;

            internal ComputeScope(DeviceContext context)
            {
                this.context = context;
                this.previousContext = activeContext;
                this.previousDepth = activeDepth;
                this.captured = activeDepth == 0 || !ReferenceEquals(activeContext, context);
                this.shader = null;
                this.buffers = null;
                this.views = null;
                this.outputs = null;
                this.samplers = null;
                if (this.captured)
                {
                    this.shader = context.ComputeShader.Get();
                    this.buffers = context.ComputeShader.GetConstantBuffers(0, 3);
                    this.views = context.ComputeShader.GetShaderResources(0, 14);
                    this.outputs = context.ComputeShader.GetUnorderedAccessViews(0, 8);
                    this.samplers = context.ComputeShader.GetSamplers(0, 8);
                }
                activeContext = context;
                activeDepth = this.captured ? 1 : activeDepth + 1;
                context.ComputeShader.SetShaderResources(0, emptyViews);
                context.ComputeShader.SetUnorderedAccessViews(0, emptyOutputs);
            }

            public void Dispose()
            {
                var stage = this.context.ComputeShader;
                stage.SetShaderResources(0, emptyViews);
                stage.SetUnorderedAccessViews(0, emptyOutputs);
                if (this.captured)
                {
                    stage.Set(this.shader);
                    stage.SetConstantBuffers(0, this.buffers);
                    stage.SetShaderResources(0, this.views);
                    stage.SetUnorderedAccessViews(0, this.outputs);
                    stage.SetSamplers(0, this.samplers);
                    this.shader?.Dispose();
                    foreach (var item in this.buffers) { item?.Dispose(); }
                    foreach (var item in this.views) { item?.Dispose(); }
                    foreach (var item in this.outputs) { item?.Dispose(); }
                    foreach (var item in this.samplers) { item?.Dispose(); }
                }
                activeContext = this.previousContext;
                activeDepth = this.previousDepth;
            }
        }

    }
}
