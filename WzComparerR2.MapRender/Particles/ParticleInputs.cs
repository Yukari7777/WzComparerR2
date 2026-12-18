using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WzComparerR2.MapRender.Particles
{
    public sealed class ParticleInputs
    {
        private readonly Dictionary<string, Vector4> values = new Dictionary<string, Vector4>();
        private readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        private readonly HashSet<string> warnings = new HashSet<string>();
        internal long Revision { get; private set; }

        public void SetValue(string key, Vector4 value)
        {
            this.values[key] = value;
            this.Revision++;
        }

        public void SetTexture(string key, Texture2D texture)
        {
            this.textures[key] = texture;
            this.Revision++;
        }

        internal Vector4 Value(string key, Vector4 fallback)
        {
            if (this.values.TryGetValue(key, out var value))
            {
                return value;
            }
            this.Warn(key);
            return fallback;
        }

        internal Texture2D Texture(string key)
        {
            if (key != null && this.textures.TryGetValue(key, out var texture))
            {
                return texture;
            }
            this.Warn(key);
            return null;
        }

        private void Warn(string key)
        {
            if (this.warnings.Add(key ?? "<unnamed>"))
            {
                Trace.TraceWarning("Particle external input '{0}' is unavailable; using its serialized fallback.", key);
            }
        }
    }
}
