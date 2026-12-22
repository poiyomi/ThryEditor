using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Thry.ThryEditor
{
    internal sealed class ProximitySurface
    {
        private const int GroupSize = 16 * 3;
        private readonly List<Vector3> _corners = new List<Vector3>();
        private readonly List<Vector4> _groups = new List<Vector4>();
        private readonly Vector3[] _buffer = new Vector3[GroupSize];
        private int _state;
        private double _builtAt;
        private Vector3 _point;
        private float _distance;

        internal float Distance(Renderer renderer, Material[] materials, Vector3 point)
        {
            int state = State(renderer);
            if (state == _state && point == _point) return _distance;
            if (state != _state && EditorApplication.timeSinceStartup - _builtAt > .1)
            {
                Build(renderer, materials);
                _state = state;
                _builtAt = EditorApplication.timeSinceStartup;
            }
            _point = point;
            return _distance = Search(point);
        }

        private static int State(Renderer renderer)
        {
            var hash = new HashCode();
            hash.Add(renderer);
            hash.Add(renderer.bounds);
            hash.Add(renderer.transform.localToWorldMatrix);
            if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
            {
                foreach (var bone in skinned.bones)
                {
                    if (bone != null) hash.Add(bone.localToWorldMatrix);
                }
                for (int i = 0; i < skinned.sharedMesh.blendShapeCount; i++)
                {
                    hash.Add(skinned.GetBlendShapeWeight(i));
                }
            }
            return hash.ToHashCode();
        }

        private float Search(Vector3 point)
        {
            int first = 0;
            float lowest = float.PositiveInfinity, nearest = float.PositiveInfinity;
            for (int i = 0; i < _groups.Count; i++)
            {
                float gap = Gap(_groups[i], point);
                if (gap < lowest)
                {
                    lowest = gap;
                    first = i;
                }
            }
            if (_groups.Count > 0) nearest = SearchGroup(first, point, nearest);
            for (int i = 0; i < _groups.Count; i++)
            {
                if (i != first && Gap(_groups[i], point) < nearest) nearest = SearchGroup(i, point, nearest);
            }
            return nearest;
        }

        private static float Gap(Vector4 group, Vector3 point) => Vector3.Distance(group, point) - group.w;

        private float SearchGroup(int group, Vector3 point, float nearest)
        {
            nearest *= nearest;
            int start = group * GroupSize, end = Mathf.Min(start + GroupSize, _corners.Count);
            for (int i = start; i < end; i += 3)
            {
                float d = SqrDistance(point, _corners[i], _corners[i + 1], _corners[i + 2]);
                if (d < nearest) nearest = d;
            }
            return Mathf.Sqrt(nearest);
        }

        private void Build(Renderer renderer, Material[] materials)
        {
            _corners.Clear();
            _groups.Clear();
            Mesh mesh = null;
            var skinned = renderer as SkinnedMeshRenderer;
            if (skinned != null) skinned.BakeMesh(mesh = new Mesh(), true);
            else if (renderer.TryGetComponent(out MeshFilter filter)) mesh = filter.sharedMesh;
            if (mesh == null) return;

            var toWorld = renderer.localToWorldMatrix;
            var vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; i++) vertices[i] = toWorld.MultiplyPoint3x4(vertices[i]);

            int firstSubMesh = renderer is MeshRenderer batched ? batched.subMeshStartIndex : 0;
            var slots = renderer.sharedMaterials;
            for (int i = 0; i < slots.Length; i++)
            {
                if (materials.Contains(slots[i]))
                {
                    foreach (int index in mesh.GetTriangles(Mathf.Min(firstSubMesh + i, mesh.subMeshCount - 1)))
                    {
                        _corners.Add(vertices[index]);
                    }
                }
            }
            if (skinned != null) Object.DestroyImmediate(mesh);

            for (int start = 0; start < _corners.Count; start += GroupSize)
            {
                _corners.CopyTo(start, _buffer, 0, Mathf.Min(GroupSize, _corners.Count - start));
                var bounds = GeometryUtility.CalculateBounds(_buffer, Matrix4x4.identity);
                Vector4 group = bounds.center;
                group.w = bounds.extents.magnitude;
                _groups.Add(group);
            }
        }

        private static float SqrDistance(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(Vector3.Cross(normal, b - a), p - a) >= 0 && Vector3.Dot(Vector3.Cross(normal, c - b), p - b) >= 0 && Vector3.Dot(Vector3.Cross(normal, a - c), p - c) >= 0)
            {
                float height = Vector3.Dot(normal, p - a);
                return height * height / normal.sqrMagnitude;
            }
            return Mathf.Min(EdgeSqrDistance(p, a, b), Mathf.Min(EdgeSqrDistance(p, b, c), EdgeSqrDistance(p, c, a)));
        }

        private static float EdgeSqrDistance(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 edge = b - a;
            float along = Mathf.Clamp01(Vector3.Dot(p - a, edge) / edge.sqrMagnitude);
            return (a + edge * along - p).sqrMagnitude;
        }
    }
}