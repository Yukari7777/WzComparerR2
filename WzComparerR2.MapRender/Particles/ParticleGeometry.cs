using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WzComparerR2.MapRender.Particles
{
    internal struct ParticleVertex : IVertexType
    {
        internal Vector3 Position;
        internal Color Color;
        internal Vector2 UV, CapDistance, Ribbon;
        private static readonly VertexDeclaration declaration = new VertexDeclaration(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Color, VertexElementUsage.Color, 0),
            new VertexElement(16, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(24, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1),
            new VertexElement(32, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 2));
        VertexDeclaration IVertexType.VertexDeclaration => declaration;
    }

    internal static class ParticleGeometry
    {
        internal sealed class Workspace
        {
            internal readonly List<ParticleVertex> Mesh = new List<ParticleVertex>();
            internal readonly List<ParticleDrawRecord> Chain = new List<ParticleDrawRecord>();
            internal readonly ParticleVertex[] Quad = new ParticleVertex[4];
            internal float[] Distances = new float[16];

            internal void EnsureDistances(int count)
            {
                if (this.Distances.Length < count)
                {
                    Array.Resize(ref this.Distances, Math.Max(count, this.Distances.Length * 2));
                }
            }
        }

        private static readonly Vector2[] corners = { Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.One };

        internal static List<ParticleVertex> BuildInto(Workspace workspace, ParticleComputeEmitter emitter, ParticleDrawRecord[] records, ParticleMaterial material, uint[] connections)
        {
            var mesh = workspace.Mesh;
            mesh.Clear();
            workspace.Chain.Clear();
            if (emitter.IsTrail)
            {
                Trails(mesh, records, emitter.Description as ParticleDesc2, connections, workspace.Quad);
            }
            else if (material.RendererName == "strip")
            {
                EventStrips(mesh, emitter, records, material);
            }
            else if (material.RendererName == "ribbon")
            {
                var chain = workspace.Chain;
                int slot = emitter.DrawStartSlot;
                for (int i = 0; i < records.Length; i++)
                {
                    if (--slot < 0)
                    {
                        slot = records.Length - 1;
                    }
                    var record = records[slot];
                    if (Visible(record))
                    {
                        chain.Add(record);
                    }
                }
                RibbonInto(mesh, chain, material, workspace);
            }
            else if (material.RendererName == "sprite")
            {
                Sprites(mesh, emitter, records, material, workspace.Quad);
            }
            else
            {
                throw new NotSupportedException("Unknown particle renderer: " + material.RendererName);
            }
            return mesh;
        }

        private static bool Visible(ParticleDrawRecord record)
        {
            return record.Size.X != 0 && FiniteRecord(record);
        }

        private static bool FiniteRecord(ParticleDrawRecord record)
        {
            return Finite(record.Position.X) && Finite(record.Position.Y)
                && Finite(record.Size.X) && Finite(record.Size.Y) && Finite(record.Rotation);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static void Sprites(List<ParticleVertex> mesh, ParticleComputeEmitter emitter, ParticleDrawRecord[] records, ParticleMaterial material, ParticleVertex[] quad)
        {
            var frame = material.Texture;
            var atlas = frame.AtlasRect ?? new Rectangle(0, 0, frame.Texture.Width, frame.Texture.Height);
            int columns = Math.Max(1, (int)material.Grid.X), rows = Math.Max(1, (int)material.Grid.Y);
            float width = atlas.Width / (float)columns, height = atlas.Height / (float)rows;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var grid = new Vector2(columns, rows);
            var cellSize = new Vector2(width, height);
            var origin = frame.Origin.ToVector2() / grid;
            var uvScale = emitter.Description.ShaderStructVersion == 2 ? Vector2.One : material.UvScale;
            for (int i = 0; i < records.Length; i++)
            {
                var particle = records[(i + emitter.DrawStartSlot) % records.Length];
                if (!Visible(particle))
                {
                    continue;
                }

                float progress = Finite(particle.Frame) ? particle.Frame : 0;
                if (emitter.Description.ShaderStructVersion != 2)
                {
                    progress = Math.Max(0, progress);
                }
                int index = Math.Min(columns * rows - 1, (int)((progress - Math.Floor(progress)) * columns * rows));
                var cell = new Vector2(index % columns, index / columns);
                var center = particle.Position + material.Offset;
                if (material.PixelPerfect)
                {
                    center = new Vector2((float)Math.Round(center.X), (float)Math.Round(center.Y));
                }
                var pixelCenter = emitter.Description.ShaderStructVersion == 2 && material.PixelPerfect
                    ? new Vector2((float)Math.Round(particle.Position.X), (float)Math.Round(particle.Position.Y)) : Vector2.Zero;
                float sine = (float)Math.Sin(particle.Rotation), cosine = (float)Math.Cos(particle.Rotation);
                for (int corner = 0; corner < 4; corner++)
                {
                    Vector2 position;
                    if (emitter.Description.ShaderStructVersion == 2)
                    {
                        if (material.PixelPerfect)
                        {
                            position = pixelCenter + (corners[corner] - new Vector2(0.5f)) * cellSize - new Vector2(0.5f);
                        }
                        else
                        {
                            var local = (corners[corner] - new Vector2(0.5f) + material.Offset) * particle.Size;
                            position = particle.Position + new Vector2(local.X * cosine + local.Y * sine, -local.X * sine + local.Y * cosine);
                        }
                    }
                    else
                    {
                        var local = (corners[corner] * cellSize - origin) * particle.Size / height;
                        position = center + new Vector2(local.X * cosine + local.Y * sine, -local.X * sine + local.Y * cosine);
                    }
                    quad[corner] = Vertex(position, (cell + corners[corner] * uvScale) / grid, particle.Color, Vector2.One);
                }
                Quad(mesh, quad[0], quad[1], quad[2], quad[3]);
            }
        }

        private static void Trails(List<ParticleVertex> mesh, ParticleDrawRecord[] records, ParticleDesc2 description, uint[] connections, ParticleVertex[] quad)
        {
            for (int i = 0; i < records.Length; i++)
            {
                var point = records[i];
                if (!Visible(point) || connections == null || connections[i] == 0)
                {
                    continue;
                }

                bool hasPrevious = i > 0 && connections[i - 1] == connections[i] && Visible(records[i - 1]);
                bool hasNext = i + 1 < records.Length && connections[i + 1] == connections[i] && Visible(records[i + 1]);
                if (!hasPrevious && !hasNext)
                {
                    continue;
                }

                var previous = hasPrevious ? records[i - 1] : point;
                var next = hasNext ? records[i + 1] : point;
                var leftPosition = hasPrevious ? (previous.Position + point.Position) * 0.5f : point.Position;
                var rightPosition = hasNext ? (point.Position + next.Position) * 0.5f : point.Position;
                float leftWidth = hasPrevious ? (previous.Size.X + point.Size.X) * 0.5f : point.Size.X;
                float rightWidth = hasNext ? (point.Size.X + next.Size.X) * 0.5f : point.Size.X;
                var leftNormal = Right(Direction(hasPrevious ? previous.Position - point.Position : point.Position - next.Position));
                var rightNormal = Right(Direction(hasNext ? point.Position - next.Position : previous.Position - point.Position));
                float leftU = description.StretchTexture ? (hasPrevious ? (previous.Size.Y + point.Size.Y) * 0.5f : point.Size.Y) : 0;
                float rightU = description.StretchTexture ? (hasNext ? (point.Size.Y + next.Size.Y) * 0.5f : point.Size.Y) : 1;
                uint leftColor = hasPrevious ? Color.Lerp(new Color { PackedValue = previous.Color }, new Color { PackedValue = point.Color }, 0.5f).PackedValue : point.Color;
                uint rightColor = hasNext ? Color.Lerp(new Color { PackedValue = point.Color }, new Color { PackedValue = next.Color }, 0.5f).PackedValue : point.Color;
                for (int corner = 0; corner < 4; corner++)
                {
                    bool atEnd = (corner & 1) != 0;
                    float side = (corner & 2) != 0 ? 0.5f : -0.5f;
                    var position = (atEnd ? rightPosition : leftPosition) + (atEnd ? rightNormal : leftNormal) * side * (atEnd ? rightWidth : leftWidth);
                    quad[corner] = Vertex(position, new Vector2(atEnd ? rightU : leftU, side + 0.5f), atEnd ? rightColor : leftColor, Vector2.One);
                }
                Quad(mesh, quad[0], quad[1], quad[2], quad[3]);
            }
        }

        private static void EventStrips(List<ParticleVertex> mesh, ParticleComputeEmitter emitter, ParticleDrawRecord[] records, ParticleMaterial material)
        {
            var links = emitter.StripLinks();
            if (links == null)
            {
                throw new NotSupportedException("Strip renderer is missing strip_link: " + emitter.Description.Name);
            }

            for (int i = 0; i < records.Length; i++)
            {
                int slot = (i + emitter.DrawStartSlot) % records.Length;
                var current = records[slot];
                uint previousId = BitConverter.ToUInt32(links, slot * 8);
                if (!Visible(current) || previousId == uint.MaxValue)
                {
                    continue;
                }

                int previousSlot = (int)(previousId % (uint)records.Length);
                var previous = records[previousSlot];
                if (previous.Id != previousId || !Visible(previous) || BitConverter.ToUInt32(links, slot * 8 + 4) != BitConverter.ToUInt32(links, previousSlot * 8 + 4))
                {
                    continue;
                }

                var delta = current.Position - previous.Position;
                if (delta.LengthSquared() < 0.00001f)
                {
                    continue;
                }

                var normal = Right(Direction(delta));
                Quad(mesh,
                    Vertex(previous.Position - normal * previous.Size.X * 0.5f, Vector2.Zero, previous.Color, Vector2.One),
                    Vertex(current.Position - normal * current.Size.X * 0.5f, Vector2.UnitX * material.UvScale, current.Color, Vector2.One),
                    Vertex(previous.Position + normal * previous.Size.X * 0.5f, Vector2.UnitY * material.UvScale, previous.Color, Vector2.One),
                    Vertex(current.Position + normal * current.Size.X * 0.5f, material.UvScale, current.Color, Vector2.One));
            }
        }

        private static void RibbonInto(List<ParticleVertex> mesh, List<ParticleDrawRecord> chain, ParticleMaterial material, Workspace workspace)
        {
            if (chain.Count < 2)
            {
                return;
            }

            workspace.EnsureDistances(chain.Count);
            var distance = workspace.Distances;
            distance[0] = 0;
            for (int i = 1; i < chain.Count; i++)
            {
                distance[i] = distance[i - 1] + Vector2.Distance(chain[i - 1].Position, chain[i].Position);
            }
            float length = Math.Max(0.00001f, distance[chain.Count - 1]);
            int tess = MathHelper.Clamp(material.Tessellation, 1, 8);
            for (int segment = 0; segment + 1 < chain.Count; segment++)
            {
                for (int step = 0; step < tess; step++)
                {
                    var before = RibbonPoint(chain, distance, segment, step - 1, tess, material.UvMode, length);
                    var start = RibbonPoint(chain, distance, segment, step, tess, material.UvMode, length);
                    var end = RibbonPoint(chain, distance, segment, step + 1, tess, material.UvMode, length);
                    var after = RibbonPoint(chain, distance, segment, step + 2, tess, material.UvMode, length);
                    var delta = end.Position - start.Position;
                    if (delta.LengthSquared() < 0.00001f)
                    {
                        continue;
                    }

                    var direction = Direction(delta);
                    var normal = Right(direction);
                    var prior = before.Position - start.Position;
                    var next = after.Position - end.Position;
                    var priorDirection = prior.LengthSquared() >= 0.00001f ? Direction(-prior) : direction;
                    var nextDirection = next.LengthSquared() >= 0.00001f ? Direction(next) : direction;
                    var startNormal = prior.LengthSquared() >= 0.00001f ? Vector2.Normalize(Right(priorDirection) + normal) : normal;
                    var endNormal = next.LengthSquared() >= 0.00001f ? Vector2.Normalize(Right(nextDirection) + normal) : normal;
                    var startClip = NormalizeSum(direction + priorDirection);
                    var endClip = NormalizeSum(direction + nextDirection);
                    float bendA = material.Smoothen != 0 ? Vector2.Dot((end.Position - before.Position) * 0.5f, normal) : 0;
                    float bendB = material.Smoothen != 0 ? Vector2.Dot((after.Position - start.Position) * 0.5f, normal) : 0;
                    float expansion = (Math.Abs(bendA) + Math.Abs(bendB)) * 0.296296f;
                    float widthA = start.Size.X + expansion, widthB = end.Size.X + expansion;
                    float bendScale = 2 / Math.Max(0.00001f, start.Size.X + end.Size.X);
                    bool tapered = material.RendererName == "ribbon";
                    Vector2 startLow = Vector2.Zero, startHigh = Vector2.Zero, endLow = Vector2.Zero, endHigh = Vector2.Zero;
                    if (tapered)
                    {
                        RibbonEdges(before, start, end, out startLow, out startHigh);
                        RibbonEdges(start, end, after, out endLow, out endHigh);
                        if (Cross(startHigh - startLow, endHigh - startHigh) * Cross(endHigh - startHigh, endLow - endHigh) < 0)
                        {
                            var swap = endLow;
                            endLow = endHigh;
                            endHigh = swap;
                        }
                        float padding = expansion * 0.5f;
                        var startAcross = Direction(startHigh - startLow);
                        var endAcross = Direction(endHigh - endLow);
                        startLow -= startAcross * padding;
                        startHigh += startAcross * padding;
                        endLow -= endAcross * padding;
                        endHigh += endAcross * padding;
                    }
                    var quad = workspace.Quad;
                    for (int corner = 0; corner < 4; corner++)
                    {
                        bool atEnd = (corner & 1) != 0;
                        float side = (corner & 2) != 0 ? 0.5f : -0.5f;
                        var point = atEnd ? end : start;
                        float width = atEnd ? widthB : widthA;
                        var position = point.Position + (atEnd ? endNormal : startNormal) * side * width;
                        if (tapered)
                        {
                            position = atEnd ? (side < 0 ? endLow : endHigh) : (side < 0 ? startLow : startHigh);
                        }
                        var clip = new Vector2(Vector2.Dot(position - start.Position, startClip), -Vector2.Dot(position - end.Position, endClip));
                        clip += new Vector2(Math.Max(0, material.ClipBias));
                        var uv = new Vector2(point.Size.Y, side * width / point.Size.X + 0.5f) * material.UvScale;
                        quad[corner] = Vertex(position, uv, point.Color, clip);
                        quad[corner].Ribbon = new Vector2(atEnd ? 1 : 0, (atEnd ? -bendB : bendA) * bendScale * material.UvScale.Y);
                    }
                    Quad(mesh, quad[0], quad[1], quad[2], quad[3]);
                }
            }
        }

        private static ParticleDrawRecord RibbonPoint(List<ParticleDrawRecord> chain, float[] distance, int segment, int step, int tess, int uvMode, float length)
        {
            if (step < 0)
            {
                if (segment == 0)
                {
                    var point = chain[0];
                    point.Position = 2 * point.Position - chain[1].Position;
                    return point;
                }
                segment--;
                step += tess;
            }
            else if (step > tess)
            {
                if (segment + 2 >= chain.Count)
                {
                    var point = chain[chain.Count - 1];
                    point.Position = 2 * point.Position - chain[chain.Count - 2].Position;
                    return point;
                }
                segment++;
                step -= tess;
            }
            var a = chain[segment];
            var b = chain[segment + 1];
            var before = segment > 0 ? chain[segment - 1].Position : 2 * a.Position - b.Position;
            var after = segment + 2 < chain.Count ? chain[segment + 2].Position : 2 * b.Position - a.Position;
            float t = step * (1f / tess);
            float t2 = t * t, t3 = t * t2;
            float start = (2 * t3 - 3 * t2) + 1;
            float startTangent = (t3 - 2 * t2) + t;
            float end = -2 * t3 + 3 * t2;
            float endTangent = t2 * t - t2;
            var position = a.Position * start + (b.Position - before) * startTangent * 0.5f;
            position += b.Position * end;
            position += (after - a.Position) * endTangent * 0.5f;
            return new ParticleDrawRecord
            {
                Position = step == 0 ? a.Position : step == tess ? b.Position : position,
                Size = new Vector2(step == 0 ? a.Size.X : step == tess ? b.Size.X : MathHelper.Lerp(a.Size.X, b.Size.X, t),
                    (step == 0 ? distance[segment] : step == tess ? distance[segment + 1] : MathHelper.Lerp(distance[segment], distance[segment + 1], t)) / (uvMode == 0 ? length : 1)),
                Color = Color.Lerp(new Color { PackedValue = a.Color }, new Color { PackedValue = b.Color }, t).PackedValue
            };
        }

        private static Vector2 Right(Vector2 value) => new Vector2(value.Y, -value.X);

        private struct RibbonLine
        {
            internal Vector2 Point, Direction;
        }

        private static void RibbonEdges(ParticleDrawRecord before, ParticleDrawRecord point, ParticleDrawRecord after, out Vector2 low, out Vector2 high)
        {
            var incoming = point.Position - before.Position;
            var outgoing = after.Position - point.Position;
            float incomingLength = incoming.Length(), outgoingLength = outgoing.Length();
            if (Vector2.Dot(incoming, outgoing) > incomingLength * outgoingLength * 0.9998f)
            {
                var normal = Right(Direction(outgoing));
                low = point.Position - normal * point.Size.X * 0.5f;
                high = point.Position + normal * point.Size.X * 0.5f;
                return;
            }
            Tangents(before, point, out var priorLow, out var priorHigh);
            Tangents(point, after, out var nextLow, out var nextHigh);
            low = Nearest(point.Position, Intersection(priorLow, nextLow), Intersection(priorHigh, nextLow));
            high = Nearest(point.Position, Intersection(priorHigh, nextHigh), Intersection(priorLow, nextHigh));
            low = LimitJoin(point.Position, low, point.Size.X * 2.5f);
            high = LimitJoin(point.Position, high, point.Size.X * 2.5f);
        }

        private static void Tangents(ParticleDrawRecord a, ParticleDrawRecord b, out RibbonLine low, out RibbonLine high)
        {
            var delta = b.Position - a.Position;
            float squared = delta.LengthSquared();
            float length = (float)Math.Sqrt(squared);
            var direction = length > 0.00001f ? new Vector2(delta.X / length, delta.Y / length) : Vector2.UnitX;
            var normal = Right(direction);
            float ra = a.Size.X * 0.5f, rb = b.Size.X * 0.5f;
            float difference = ra - rb;
            if (difference * difference < squared)
            {
                float sine = difference / length;
                float cosine = (float)Math.Sqrt(Math.Max(0, 1 - sine * sine));
                var lowNormal = Vector2.Normalize(delta * sine - Right(delta) * cosine);
                var highNormal = Vector2.Normalize(delta * sine + Right(delta) * cosine);
                low = new RibbonLine { Point = a.Position + lowNormal * ra, Direction = new Vector2(-lowNormal.Y, lowNormal.X) };
                high = new RibbonLine { Point = a.Position + highNormal * ra, Direction = new Vector2(-highNormal.Y, highNormal.X) };
            }
            else
            {
                var lowPoint = a.Position - normal * ra;
                var highPoint = a.Position + normal * ra;
                low = new RibbonLine { Point = lowPoint, Direction = Vector2.Normalize(b.Position - normal * rb - lowPoint) };
                high = new RibbonLine { Point = highPoint, Direction = Vector2.Normalize(b.Position + normal * rb - highPoint) };
            }
        }

        private static Vector2 Intersection(RibbonLine a, RibbonLine b)
        {
            float cross = Cross(a.Direction, b.Direction);
            return Math.Abs(cross) >= 0.0001f ? a.Point + a.Direction * (Cross(b.Point - a.Point, b.Direction) / cross) : (a.Point + b.Point) * 0.5f;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        private static Vector2 Nearest(Vector2 center, Vector2 a, Vector2 b)
        {
            return Vector2.DistanceSquared(center, a) <= Vector2.DistanceSquared(center, b) ? a : b;
        }

        private static Vector2 LimitJoin(Vector2 center, Vector2 point, float limit)
        {
            var delta = point - center;
            float squared = delta.LengthSquared();
            return squared > limit * limit ? center + delta * (limit * (1f / (float)Math.Sqrt(squared))) : point;
        }

        private static Vector2 NormalizeSum(Vector2 value)
        {
            float length = value.Length();
            return length > 0.00001f ? new Vector2(value.X / length, value.Y / length) : value;
        }

        private static Vector2 Direction(Vector2 value)
        {
            return value.LengthSquared() > 0.00001f ? Vector2.Normalize(value) : Vector2.UnitX;
        }

        private static ParticleVertex Vertex(Vector2 position, Vector2 uv, uint color, Vector2 capDistance)
        {
            return new ParticleVertex { Position = new Vector3(position, 0), Color = new Color { PackedValue = color }, UV = uv, CapDistance = capDistance };
        }

        private static void Quad(List<ParticleVertex> mesh, ParticleVertex a, ParticleVertex b, ParticleVertex c, ParticleVertex d)
        {
            mesh.Add(a); mesh.Add(b); mesh.Add(c);
            mesh.Add(c); mesh.Add(b); mesh.Add(d);
        }
    }
}
