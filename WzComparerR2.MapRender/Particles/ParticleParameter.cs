using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WzComparerR2.WzLib;

namespace WzComparerR2.MapRender.Particles
{
    public sealed class ParticleParameter
    {
        public int Components { get; private set; }
        public int Mode { get; private set; }
        private Vector4 lower, upper;
        public string InputKey { get; private set; }
        public string TextureKey { get; private set; }
        public int TextureSlot { get; private set; }
        internal Texture2D Texture { get; set; }
        private readonly List<CurveSegment>[][] curves = { new List<CurveSegment>[4], new List<CurveSegment>[4] };
        private float salt;
        internal Vector4 Lower => this.lower;
        internal Vector4 Upper => this.upper;
        private Vector4 curveMultiplier = Vector4.One;
        internal Vector4 SampleCurve(int set, float time) => this.Curve(set, time, set == 0 ? this.lower : this.upper);

        internal Vector4 GetCurveMultiplier(int set)
        {
            var result = this.curveMultiplier;
            for (int channel = 0; channel < 4; channel++)
            {
                if (channel >= this.Components || this.curves[set][channel] == null || this.curves[set][channel].Count == 0)
                {
                    SetChannel(ref result, channel, 1f);
                }
            }
            return result;
        }

        internal static float Number(Wz_Node node, float fallback = 0)
        {
            return node?.Value == null ? fallback : Convert.ToSingle(node.Value);
        }

        private static float ReadCurveMultiplier(Wz_Node node)
        {
            return Number(node, 1f);
        }

        internal static Vector4 Vector(Wz_Node node)
        {
            return new Vector4(Number(node?.Nodes["x"]), Number(node?.Nodes["y"]), Number(node?.Nodes["z"]), Number(node?.Nodes["w"]));
        }

        internal static ParticleParameter CreateZero(int components)
        {
            if (components < 0 || components > 4)
            {
                throw new ArgumentOutOfRangeException(nameof(components));
            }
            return new ParticleParameter
            {
                Components = components,
                Mode = components == 0 ? 4 : 0,
                lower = Vector4.Zero,
                upper = Vector4.Zero
            };
        }

        internal static ParticleParameter ReadValue(Wz_Node node, float fallback)
        {
            if (node == null)
            {
                return Constant(new Vector4(fallback), 1);
            }
            if (node.Nodes["element_count"] != null)
            {
                return Read(node);
            }
            if (node.Value is string key && !float.TryParse(key, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                var parameter = Constant(new Vector4(fallback), 1);
                parameter.Mode = 6;
                parameter.InputKey = key;
                return parameter;
            }
            return Constant(new Vector4(Number(node, fallback)), 1);
        }

        internal static ParticleParameter Constant(Vector4 value, int components)
        {
            var parameter = CreateZero(components);
            parameter.lower = parameter.upper = value;
            return parameter;
        }

        internal ParticleParameter Resolve(ParticleInputs inputs)
        {
            return this.Mode == 6 && !string.IsNullOrEmpty(this.InputKey)
                ? Constant(inputs.Value(this.InputKey, this.lower), this.Components) : this;
        }

        internal ParticleParameter WithComponents(int components)
        {
            var copy = (ParticleParameter)this.MemberwiseClone();
            copy.Components = components;
            return copy;
        }

        internal static ParticleParameter Read(Wz_Node node)
        {
            if (node == null)
            {
                return null;
            }
            var parameter = new ParticleParameter
            {
                Components = node.Nodes["element_count"].GetValueEx(1), Mode = node.Nodes["variable_type"].GetValueEx(0),
                InputKey = node.Nodes["fboard_key"].GetValueEx<string>(null),
                TextureKey = node.Nodes["texture"]?.Value as string,
                TextureSlot = node.Nodes["texture_slot"].GetValueEx(0),
                lower = Vector(node.Nodes["fvalue0"]), upper = Vector(node.Nodes["fvalue1"]),
                curveMultiplier = new Vector4(ReadCurveMultiplier(node.Nodes["fvalue0"]?.Nodes["x"]), ReadCurveMultiplier(node.Nodes["fvalue0"]?.Nodes["y"]),
                    ReadCurveMultiplier(node.Nodes["fvalue0"]?.Nodes["z"]), ReadCurveMultiplier(node.Nodes["fvalue0"]?.Nodes["w"]))
            };
            foreach (char ch in node.Text)
            {
                parameter.salt = (parameter.salt * 17 + ch) % 8192;
            }
            for (int set = 0; set < 2; set++)
            {
                var curve = node.Nodes["cvalue" + set] ?? node.Nodes["curve_value" + set];
                for (int channel = 0; channel < 4; channel++)
                {
                    var source = curve?.Nodes[channel.ToString()];
                    if (source == null)
                    {
                        continue;
                    }
                    var segments = new List<CurveSegment>();
                    foreach (var part in source.Nodes)
                    {
                        segments.Add(new CurveSegment
                        {
                            Begin = Number(part.Nodes["begin"]), End = Number(part.Nodes["end"]),
                            A = Number(part.Nodes["p0"]), B = Number(part.Nodes["p1"]), C = Number(part.Nodes["p2"]), D = Number(part.Nodes["p3"])
                        });
                    }
                    segments.Sort((a, b) => a.Begin != b.Begin ? a.Begin.CompareTo(b.Begin) : a.End.CompareTo(b.End));
                    parameter.curves[set][channel] = segments;
                }
            }
            return parameter;
        }

        public Vector4 Sample(float time, float random)
        {
            int mode = this.Mode == 6 ? 0 : this.Mode;
            var a = (mode == 2 || mode == 3) ? this.Curve(0, time, this.lower) * this.GetCurveMultiplier(0) : this.lower;
            if (mode == 0 || mode == 2)
            {
                return a;
            }
            var b = mode == 3 ? this.Curve(1, time, this.upper) * this.GetCurveMultiplier(1) : this.upper;
            float sharedMix = Hash(random + this.salt);
            var mix = mode == 7 ? new Vector4(sharedMix) : new Vector4(sharedMix, Hash(random + this.salt + 1), Hash(random + this.salt + 2), Hash(random + this.salt + 3));
            return a + (b - a) * mix;
        }

        private Vector4 Curve(int set, float time, Vector4 fallback)
        {
            var result = fallback;
            for (int channel = 0; channel < Math.Min(this.Components, 4); channel++)
            {
                var segments = this.curves[set][channel];
                if (segments == null || segments.Count == 0)
                {
                    continue;
                }
                SetChannel(ref result, channel, segments[segments.Count - 1].D);
                foreach (var segment in segments)
                {
                    if (time < segment.Begin)
                    {
                        SetChannel(ref result, channel, segment.A);
                        break;
                    }
                    if (time <= segment.End && segment.End > segment.Begin)
                    {
                        float t = MathHelper.Clamp((time - segment.Begin) / (segment.End - segment.Begin), 0, 1);
                        float s = 1 - t;
                        SetChannel(ref result, channel, s * s * s * segment.A + 3 * s * s * t * segment.B + 3 * s * t * t * segment.C + t * t * t * segment.D);
                        break;
                    }
                }
            }
            return result;
        }

        internal Vector4[] RasterizeCurve(int set, int resolution)
        {
            var samples = new Vector4[resolution];
            var multiplier = this.GetCurveMultiplier(set);
            for (int channel = 0; channel < Math.Min(this.Components, 4); channel++)
            {
                var segments = this.curves[set][channel];
                if (segments == null)
                {
                    continue;
                }
                float scale = channel == 0 ? multiplier.X : channel == 1 ? multiplier.Y : channel == 2 ? multiplier.Z : multiplier.W;
                foreach (var segment in segments)
                {
                    int begin = (int)Math.Round(segment.Begin * resolution, MidpointRounding.AwayFromZero);
                    int end = (int)Math.Round(segment.End * resolution, MidpointRounding.AwayFromZero);
                    int count = end - begin;
                    if (count <= 0)
                    {
                        continue;
                    }
                    for (int i = Math.Max(0, begin); i < Math.Min(resolution, end); i++)
                    {
                        float t = (i - begin) / (float)(count - 1);
                        float u = 1 - t;
                        float value = (u * u * u * segment.A + 3 * u * u * t * segment.B + 3 * u * t * t * segment.C + t * t * t * segment.D) * scale;
                        SetChannel(ref samples[i], channel, value);
                    }
                }
            }
            return samples;
        }

        private static void SetChannel(ref Vector4 value, int channel, float component)
        {
            switch (channel)
            {
                case 0: value.X = component; break;
                case 1: value.Y = component; break;
                case 2: value.Z = component; break;
                case 3: value.W = component; break;
            }
        }

        internal double Integrate(float begin, float end, float random)
        {
            if (end <= begin)
            {
                return 0;
            }
            double a = this.IntegrateCurve(0, begin, end, this.lower.X) * this.GetCurveMultiplier(0).X;
            if (this.Mode == 0 || this.Mode == 6)
            {
                return (end - begin) * this.lower.X;
            }
            if (this.Mode == 2)
            {
                return a;
            }
            if (this.Mode != 3)
            {
                return (end - begin) * this.Sample(begin, random).X;
            }
            double b = this.IntegrateCurve(1, begin, end, this.upper.X) * this.GetCurveMultiplier(1).X;
            return a + (b - a) * Hash(random + this.salt);
        }

        internal float MaximumScalar()
        {
            if (this.Mode != 2 && this.Mode != 3)
            {
                return this.Mode == 0 || this.Mode == 6 ? this.lower.X : Math.Max(this.lower.X, this.upper.X);
            }
            float maximum = float.NegativeInfinity;
            for (int set = 0; set < (this.Mode == 3 ? 2 : 1); set++)
            {
                var segments = this.curves[set][0];
                if (segments == null || segments.Count == 0)
                {
                    maximum = Math.Max(maximum, set == 0 ? this.lower.X : this.upper.X);
                    continue;
                }
                float multiplier = this.GetCurveMultiplier(set).X;
                foreach (var segment in segments)
                {
                    maximum = Math.Max(maximum, Math.Max(segment.A * multiplier, segment.D * multiplier));
                    double a = -segment.A + 3 * segment.B - 3 * segment.C + segment.D;
                    double b = 2 * (segment.A - 2 * segment.B + segment.C), c = segment.B - segment.A;
                    if (Math.Abs(a) < 1e-12)
                    {
                        maximum = Math.Max(maximum, segment.Extremum(Math.Abs(b) > 1e-12 ? -c / b : -1, multiplier));
                    }
                    else if (b * b - 4 * a * c >= 0)
                    {
                        double root = Math.Sqrt(b * b - 4 * a * c);
                        maximum = Math.Max(maximum, segment.Extremum((-b + root) / (2 * a), multiplier));
                        maximum = Math.Max(maximum, segment.Extremum((-b - root) / (2 * a), multiplier));
                    }
                }
            }
            return maximum;
        }

        private double IntegrateCurve(int set, float begin, float end, float fallback)
        {
            var segments = this.curves[set][0];
            if (segments == null || segments.Count == 0)
            {
                return (end - begin) * fallback;
            }
            double sum = 0;
            float cursor = begin;
            foreach (var segment in segments)
            {
                if (cursor < segment.Begin)
                {
                    float stop = Math.Min(end, segment.Begin);
                    sum += (stop - cursor) * segment.A;
                    cursor = stop;
                }
                if (cursor >= end)
                {
                    break;
                }
                if (segment.End > cursor && segment.End > segment.Begin)
                {
                    float stop = Math.Min(end, segment.End);
                    double length = segment.End - segment.Begin;
                    sum += length * (segment.Primitive((stop - segment.Begin) / length) - segment.Primitive((cursor - segment.Begin) / length));
                    cursor = stop;
                }
            }
            return sum + Math.Max(0, end - cursor) * segments[segments.Count - 1].D;
        }

        internal static float Hash(float seed)
        {
            double value = Math.Sin(seed * 12.9898 + 78.233) * 43758.5453;
            return (float)(value - Math.Floor(value));
        }

        private struct CurveSegment
        {
            internal float Begin, End, A, B, C, D;

            internal double Primitive(double t)
            {
                return t * (this.A + t * (1.5 * (this.B - this.A) + t * (this.A - 2 * this.B + this.C + t * (-this.A + 3 * this.B - 3 * this.C + this.D) / 4)));
            }

            internal float Extremum(double t, float multiplier)
            {
                double s = 1 - t;
                return t > 0 && t < 1 ? (float)((s * s * s * this.A + 3 * s * s * t * this.B + 3 * s * t * t * this.C + t * t * t * this.D) * multiplier) : float.NegativeInfinity;
            }
        }
    }
}
