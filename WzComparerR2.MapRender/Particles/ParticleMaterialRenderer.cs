using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WzComparerR2.MapRender.Particles
{
    internal sealed class ParticleMaterialRenderer : IDisposable
    {
        private readonly GraphicsDevice graphics;
        private readonly Dictionary<int, BlendState> blends = new Dictionary<int, BlendState>();
        private Texture2D white;
        private readonly Effect meshEffect;
        private ParticleVertex[] vertices = new ParticleVertex[1024];

        internal ParticleMaterialRenderer(GraphicsDevice graphics)
        {
            this.graphics = graphics;
            using (var stream = typeof(ParticleMaterialRenderer).Assembly.GetManifestResourceStream("WzComparerR2.MapRender.Effects.Resources.Native.ParticleMesh.mgfxo"))
            using (var reader = new BinaryReader(stream ?? throw new InvalidOperationException("Missing ParticleMesh.mgfxo.")))
            {
                this.meshEffect = new Effect(graphics, reader.ReadBytes((int)stream.Length));
            }
            this.white = new Texture2D(graphics, 1, 1);
            this.white.SetData(new[] { Color.White });
        }

        internal void Draw(ModularParticleEffect effect, Vector2 position, Matrix camera)
        {
            if (effect.Emitters.Count == 0)
            {
                return;
            }
            var projection = Matrix.CreateOrthographicOffCenter(0, this.graphics.Viewport.Width, this.graphics.Viewport.Height, 0, 0, 1);
            var translation = Matrix.CreateTranslation(position.X, position.Y, 0);
            var blend = this.graphics.BlendState;
            var depth = this.graphics.DepthStencilState;
            var raster = this.graphics.RasterizerState;
            var texture0 = this.graphics.Textures[0];
            var texture1 = this.graphics.Textures[1];
            var sampler0 = this.graphics.SamplerStates[0];
            var sampler1 = this.graphics.SamplerStates[1];
            var indices = this.graphics.Indices;
            try
            {
                this.graphics.DepthStencilState = DepthStencilState.None;
                this.graphics.RasterizerState = RasterizerState.CullNone;
                using (new ParticleComputeEmitter.ComputeScope(effect.Emitters[0].Context))
                {
                    foreach (var emitter in effect.Emitters)
                    {
                        for (int index = 0; index < emitter.Description.Materials.Count; index++)
                        {
                            var material = emitter.Description.Materials[index];
                            if (material.Texture?.Texture != null || material.RendererName == "strip")
                            {
                                emitter.PrepareGeometry(index);
                            }
                        }
                    }
                    foreach (var emitter in effect.Emitters)
                    {
                        var transform = (emitter.LocalSpace && !emitter.IsTrail ? emitter.Transform : Matrix.Identity) * translation * camera * projection;
                        var maskTransform = Matrix.Identity;
                        if (!emitter.LocalSpace)
                        {
                            var world = emitter.Transform;
                            maskTransform.M11 = world.M11; maskTransform.M12 = world.M21;
                            maskTransform.M21 = world.M12; maskTransform.M22 = world.M22;
                            maskTransform.M41 = -(world.M11 * world.M41 + world.M12 * world.M42);
                            maskTransform.M42 = -(world.M21 * world.M41 + world.M22 * world.M42);
                        }
                        effect.Trails.TryGetValue(emitter, out var trail);
                        for (int materialIndex = 0; materialIndex < emitter.Description.Materials.Count; materialIndex++)
                        {
                            var material = emitter.Description.Materials[materialIndex];
                            var frame = material.Texture;
                            var texture = frame?.Texture ?? (material.RendererName == "strip" ? this.white : null);
                            if (texture == null)
                            {
                                continue;
                            }
                            var mesh = emitter.Geometry(materialIndex, trail?.Connections);
                            if (mesh.Count == 0)
                            {
                                continue;
                            }
                            if (this.vertices.Length < mesh.Count)
                            {
                                Array.Resize(ref this.vertices, Math.Max(mesh.Count, this.vertices.Length * 2));
                            }
                            mesh.CopyTo(this.vertices);
                            var atlas = frame?.AtlasRect ?? new Rectangle(0, 0, texture.Width, texture.Height);
                            this.meshEffect.Parameters["Transform"].SetValue(transform);
                            this.meshEffect.Parameters["MaskTransform"].SetValue(maskTransform);
                            this.meshEffect.Parameters["SpriteTexture"].SetValue(texture);
                            this.meshEffect.Parameters["WrapTexture"].SetValue(emitter.Description.ShaderStructVersion == 2 ? 0f : 1f);
                            this.meshEffect.Parameters["TextureRect"].SetValue(new Vector4(atlas.X / (float)texture.Width, atlas.Y / (float)texture.Height,
                                atlas.Width / (float)texture.Width, atlas.Height / (float)texture.Height));
                            var desc = emitter.Description;
                            var maskFrame = desc.MaskType == 0 || material.RendererName != "sprite" || emitter.IsTrail ? null : desc.MaskTexture;
                            var mask = maskFrame?.Texture;
                            var maskAtlas = maskFrame?.AtlasRect ?? new Rectangle(0, 0, mask?.Width ?? 1, mask?.Height ?? 1);
                            this.meshEffect.Parameters["MaskTexture"].SetValue(mask ?? this.white);
                            this.meshEffect.Parameters["MaskTextureRect"].SetValue(mask == null ? new Vector4(0, 0, 1, 1)
                                : new Vector4(maskAtlas.X / (float)mask.Width, maskAtlas.Y / (float)mask.Height,
                                    maskAtlas.Width / (float)mask.Width, maskAtlas.Height / (float)mask.Height));
                            this.meshEffect.Parameters["MaskType"].SetValue(mask == null ? 0f : desc.MaskType);
                            this.meshEffect.Parameters["MaskRect"].SetValue(desc.MaskRect);
                            // Particle lighting inputs are not connected; render without light_enabled/light_multiplier color compensation.
                            this.graphics.BlendState = this.BlendFor(material);
                            this.graphics.SamplerStates[0] = material.PixelPerfect ? SamplerState.PointClamp : SamplerState.LinearClamp;
                            this.graphics.SamplerStates[1] = SamplerState.LinearClamp;
                            foreach (var pass in this.meshEffect.CurrentTechnique.Passes)
                            {
                                pass.Apply();
                                this.graphics.DrawUserPrimitives(PrimitiveType.TriangleList, this.vertices, 0, mesh.Count / 3);
                            }
                        }
                    }
                }
            }
            finally
            {
                this.graphics.BlendState = blend;
                this.graphics.DepthStencilState = depth;
                this.graphics.RasterizerState = raster;
                this.graphics.SamplerStates[0] = sampler0;
                this.graphics.SamplerStates[1] = sampler1;
                this.graphics.Textures[0] = texture0;
                this.graphics.Textures[1] = texture1;
                this.graphics.Indices = indices;
                this.graphics.SetVertexBuffer(null);
            }
        }

        private BlendState BlendFor(ParticleMaterial material)
        {
            int key = material.BlendEnabled ? ((int)material.SourceBlend << 8) | (int)material.DestinationBlend : 0;
            if (!this.blends.TryGetValue(key, out var blend))
            {
                blend = new BlendState
                {
                    ColorSourceBlend = material.BlendEnabled ? ConvertBlend(material.SourceBlend, false) : Blend.One,
                    ColorDestinationBlend = material.BlendEnabled ? ConvertBlend(material.DestinationBlend, false) : Blend.Zero,
                    AlphaSourceBlend = material.BlendEnabled ? ConvertBlend(material.SourceBlend, true) : Blend.One,
                    AlphaDestinationBlend = material.BlendEnabled ? ConvertBlend(material.DestinationBlend, true) : Blend.Zero,
                    ColorBlendFunction = BlendFunction.Add, AlphaBlendFunction = BlendFunction.Add
                };
                this.blends.Add(key, blend);
            }
            return blend;
        }

        private static Blend ConvertBlend(ParticleBlendFunc value, bool alpha)
        {
            switch (value)
            {
                case ParticleBlendFunc.ZERO: return Blend.Zero;
                case ParticleBlendFunc.ONE: return Blend.One;
                case ParticleBlendFunc.SRC_COLOR: return alpha ? Blend.SourceAlpha : Blend.SourceColor;
                case ParticleBlendFunc.INV_SRC_COLOR: return alpha ? Blend.InverseSourceAlpha : Blend.InverseSourceColor;
                case ParticleBlendFunc.SRC_ALPHA: return Blend.SourceAlpha;
                case ParticleBlendFunc.INV_SRC_ALPHA: return Blend.InverseSourceAlpha;
                case ParticleBlendFunc.DEST_ALPHA: return Blend.DestinationAlpha;
                case ParticleBlendFunc.INV_DEST_ALPHA: return Blend.InverseDestinationAlpha;
                case ParticleBlendFunc.DEST_COLOR: return alpha ? Blend.DestinationAlpha : Blend.DestinationColor;
                case ParticleBlendFunc.INV_DEST_COLOR: return alpha ? Blend.InverseDestinationAlpha : Blend.InverseDestinationColor;
                default: throw new NotSupportedException("Unknown particle blend factor: " + value);
            }
        }

        public void Dispose()
        {
            foreach (var blend in this.blends.Values)
            {
                blend.Dispose();
            }
            this.blends.Clear();
            this.white?.Dispose();
            this.meshEffect.Dispose();
        }
    }
}
