using System.Collections.Generic;
using Microsoft.Xna.Framework;
using WzComparerR2.Animation;

namespace WzComparerR2.MapRender.Particles
{
    public class ParticleDesc1
    {
        public string Name { get; set; }
        public int ShaderStructVersion { get; set; }
        public int? ConstantSlotCount { get; set; }
        public int? CurveSlotCount { get; set; }
        public int? TextureSlotCount { get; set; }
        public int MaxParticleCount { get; set; }
        public float BurstCount { get; set; }
        public ParticleParameter BurstCountParameter { get; set; }
        public ParticleParameter BurstRateParameter { get; set; }
        public int SpawnSourceEvent { get; set; }
        public List<ParticleEventRegion> Events { get; } = new List<ParticleEventRegion>();
        public List<string> SourceEvents { get; } = new List<string>();
        public List<ParticleModuleBuffer> ModuleBuffers { get; } = new List<ParticleModuleBuffer>();
        public float MaskType { get; set; }
        public Vector4 MaskRect { get; set; }
        public Frame MaskTexture { get; set; }
        public bool LightEnabled { get; set; }
        public float LightMultiplier { get; set; } = 1;
        public float BurstRate { get; set; }
        public float BurstOverDistance { get; set; }
        public float EmitterLifeTime { get; set; }
        public float DesignedFps { get; set; }
        public bool Loop { get; set; }
        public bool Prewarm { get; set; }
        public float PrewarmTime { get; set; }
        public float PrewarmFps { get; set; }
        public float LongestLifeTime { get; set; }
        public ParticleProgramInfo UpdateProgram { get; set; }
        public List<ParticleModule> Initializers { get; } = new List<ParticleModule>();
        public List<ParticleModule> Updaters { get; } = new List<ParticleModule>();
        public List<ParticleMaterial> Materials { get; } = new List<ParticleMaterial>();
    }

    public sealed class ParticleDesc2 : ParticleDesc1
    {
        public float LifeTime { get; set; }
        public float MinimumDistance { get; set; }
        public float ReceiveRate { get; set; }
        public float Probability { get; set; }
        public bool DieWithSource { get; set; }
        public bool SizeAffectsLife { get; set; }
        public bool SizeAffectsWidth { get; set; }
        public bool StretchTexture { get; set; }
    }

    public sealed class ParticleModule
    {
        public string Name { get; set; }
        public Dictionary<string, ParticleParameter> Parameters { get; } = new Dictionary<string, ParticleParameter>();

        internal List<ParticleParameter> OrderedParameters { get; } = new List<ParticleParameter>();
    }

    public sealed class ParticleMaterial
    {
        public string RendererName { get; set; } = "sprite";
        public int Tessellation { get; set; } = 1;
        public float Smoothen { get; set; }
        public float ClipBias { get; set; }
        public int UvMode { get; set; }
        public Frame Texture { get; set; }
        public Vector2 Grid { get; set; } = Vector2.One;
        public Vector2 Offset { get; set; }
        public Vector2 UvScale { get; set; } = Vector2.One;
        public bool BlendEnabled { get; set; }
        public ParticleBlendFunc SourceBlend { get; set; }
        public ParticleBlendFunc DestinationBlend { get; set; }
        public bool PixelPerfect { get; set; }
        public ParticleProgramInfo OutputProgram { get; set; }
        public List<ParticleModule> Modules { get; } = new List<ParticleModule>();
    }

    public sealed class ParticleEventRegion
    {
        public string Name { get; set; }
        public int MaxEventsPerSource { get; set; }
    }

    public sealed class ParticleModuleBuffer
    {
        public string Name { get; set; }
        public int Slot { get; set; }
        public int Stride { get; set; }
        public int Sizing { get; set; }
        public int FixedCount { get; set; }
        public int InitialValue { get; set; }
    }

}
