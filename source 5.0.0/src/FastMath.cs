using System;
using System.Runtime.CompilerServices;
using U = UnityEngine;

// SPT 5.0 only. In the 5.0 game even a + b of two vectors is a call through to the engine (il2cpp_runtime_invoke, and a new
// object for the answer), some hundred times the cost of the sum, and the hand code makes thousands of them. The types here
// carry the names of Unity's, so inside this namespace they are the ones used: same fields, same formulas, worked out here.
// They turn into Unity's own (and back) by themselves wherever one is handed to the game. Things that are rare, or whose
// exact Unity behaviour matters more than the time (LookRotation, FromToRotation, Euler...), still ask the engine.

namespace ScopeHandjob
{
    internal static class Mathf
    {
        internal const float PI = (float)Math.PI;
        internal const float Deg2Rad = PI * 2f / 360f;
        internal const float Rad2Deg = 1f / Deg2Rad;
        internal const float Infinity = float.PositiveInfinity;
        internal const float Epsilon = float.Epsilon;

        internal static float Abs(float f) => Math.Abs(f);
        internal static int Abs(int i) => Math.Abs(i);
        internal static float Sqrt(float f) => MathF.Sqrt(f);
        internal static float Sin(float f) => MathF.Sin(f);
        internal static float Cos(float f) => MathF.Cos(f);
        internal static float Tan(float f) => MathF.Tan(f);
        internal static float Asin(float f) => MathF.Asin(f);
        internal static float Acos(float f) => MathF.Acos(f);
        internal static float Atan(float f) => MathF.Atan(f);
        internal static float Atan2(float y, float x) => MathF.Atan2(y, x);
        internal static float Exp(float f) => MathF.Exp(f);
        internal static float Pow(float f, float p) => MathF.Pow(f, p);
        internal static float Log(float f) => MathF.Log(f);
        internal static float Floor(float f) => MathF.Floor(f);
        internal static float Ceil(float f) => MathF.Ceiling(f);
        internal static float Round(float f) => MathF.Round(f);
        internal static int FloorToInt(float f) => (int)Math.Floor((double)f);
        internal static int CeilToInt(float f) => (int)Math.Ceiling((double)f);
        internal static int RoundToInt(float f) => (int)Math.Round((double)f);
        internal static float Sign(float f) => f >= 0f ? 1f : -1f;
        internal static float Min(float a, float b) => a < b ? a : b;
        internal static float Max(float a, float b) => a > b ? a : b;
        internal static int Min(int a, int b) => a < b ? a : b;
        internal static int Max(int a, int b) => a > b ? a : b;

        internal static float Min(params float[] v)
        {
            if (v.Length == 0) return 0f;
            float m = v[0];
            for (int i = 1; i < v.Length; i++) if (v[i] < m) m = v[i];
            return m;
        }

        internal static float Max(params float[] v)
        {
            if (v.Length == 0) return 0f;
            float m = v[0];
            for (int i = 1; i < v.Length; i++) if (v[i] > m) m = v[i];
            return m;
        }

        internal static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
        internal static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
        internal static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
        internal static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        internal static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
        internal static float InverseLerp(float a, float b, float v) => a != b ? Clamp01((v - a) / (b - a)) : 0f;
        internal static float MoveTowards(float current, float target, float step) =>
            Math.Abs(target - current) <= step ? target : current + Sign(target - current) * step;
        internal static float SmoothStep(float from, float to, float t)
        {
            t = Clamp01(t);
            t = -2f * t * t * t + 3f * t * t;
            return to * t + from * (1f - t);
        }
        internal static float Repeat(float t, float length) => Clamp(t - MathF.Floor(t / length) * length, 0f, length);
        internal static float DeltaAngle(float current, float target)
        {
            float d = Repeat(target - current, 360f);
            return d > 180f ? d - 360f : d;
        }
        internal static bool Approximately(float a, float b) =>
            Math.Abs(b - a) < Max(1E-06f * Max(Math.Abs(a), Math.Abs(b)), float.Epsilon * 8f);
        internal static float HalfToFloat(ushort v) => (float)BitConverter.UInt16BitsToHalf(v);
    }

    internal struct Vector3 : IEquatable<Vector3>
    {
        internal float x, y, z;

        internal Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        internal Vector3(float x, float y) { this.x = x; this.y = y; z = 0f; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator Vector3(U.Vector3 v) => Unsafe.As<U.Vector3, Vector3>(ref v);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator U.Vector3(Vector3 v) => Unsafe.As<Vector3, U.Vector3>(ref v);

        internal static Vector3 zero => default;
        internal static Vector3 one => new Vector3(1f, 1f, 1f);
        internal static Vector3 up => new Vector3(0f, 1f, 0f);
        internal static Vector3 down => new Vector3(0f, -1f, 0f);
        internal static Vector3 left => new Vector3(-1f, 0f, 0f);
        internal static Vector3 right => new Vector3(1f, 0f, 0f);
        internal static Vector3 forward => new Vector3(0f, 0f, 1f);
        internal static Vector3 back => new Vector3(0f, 0f, -1f);
        internal static Vector3 positiveInfinity => new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        internal static Vector3 negativeInfinity => new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

        internal float this[int i]
        {
            get => i == 0 ? x : i == 1 ? y : i == 2 ? z : throw new IndexOutOfRangeException("Invalid Vector3 index!");
            set
            {
                if (i == 0) x = value;
                else if (i == 1) y = value;
                else if (i == 2) z = value;
                else throw new IndexOutOfRangeException("Invalid Vector3 index!");
            }
        }

        internal float sqrMagnitude => x * x + y * y + z * z;
        internal float magnitude => MathF.Sqrt(x * x + y * y + z * z);
        internal Vector3 normalized
        {
            get
            {
                float m = magnitude;
                return m > 1E-05f ? new Vector3(x / m, y / m, z / m) : default;
            }
        }
        internal void Normalize() => this = normalized;

        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator +(U.Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator +(Vector3 a, U.Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator -(U.Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator -(Vector3 a, U.Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
        public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        public static Vector3 operator *(float d, Vector3 a) => new Vector3(a.x * d, a.y * d, a.z * d);
        public static Vector3 operator *(U.Quaternion q, Vector3 p) => (Quaternion)q * p;
        public static Vector3 operator /(Vector3 a, float d) => new Vector3(a.x / d, a.y / d, a.z / d);
        public static bool operator ==(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 9.99999944E-11f;
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
        public bool Equals(Vector3 o) => x == o.x && y == o.y && z == o.z;
        public override bool Equals(object o) => o is Vector3 v && Equals(v);
        public override int GetHashCode() => HashCode.Combine(x, y, z);

        internal static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        internal static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        internal static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
        internal static Vector3 Normalize(Vector3 a) => a.normalized;
        internal static Vector3 Scale(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);
        internal static Vector3 Min(Vector3 a, Vector3 b) => new Vector3(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Min(a.z, b.z));
        internal static Vector3 Max(Vector3 a, Vector3 b) => new Vector3(Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y), Mathf.Max(a.z, b.z));
        internal static Vector3 Lerp(Vector3 a, Vector3 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        }
        internal static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) => new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        internal static Vector3 MoveTowards(Vector3 current, Vector3 target, float step)
        {
            Vector3 d = target - current;
            float sq = d.sqrMagnitude;
            if (sq == 0f || (step >= 0f && sq <= step * step)) return target;
            return current + d * (step / MathF.Sqrt(sq));
        }
        internal static Vector3 Project(Vector3 v, Vector3 n)
        {
            float sq = Dot(n, n);
            return sq < float.Epsilon ? default : n * (Dot(v, n) / sq);
        }
        internal static Vector3 ProjectOnPlane(Vector3 v, Vector3 n)
        {
            float sq = Dot(n, n);
            return sq < float.Epsilon ? v : v - n * (Dot(v, n) / sq);
        }
        internal static float Angle(Vector3 from, Vector3 to)
        {
            float m = (float)Math.Sqrt((double)from.sqrMagnitude * to.sqrMagnitude);
            return m < 1E-15f ? 0f : (float)Math.Acos(Mathf.Clamp(Dot(from, to) / m, -1f, 1f)) * 57.29578f;
        }
        internal static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis) => Angle(from, to) * Mathf.Sign(Dot(axis, Cross(from, to)));

        internal static Vector3 RotateTowards(Vector3 current, Vector3 target, float radians, float magnitude) => U.Vector3.RotateTowards(current, target, radians, magnitude);
        internal static Vector3 Slerp(Vector3 a, Vector3 b, float t) => U.Vector3.Slerp(a, b, t);

        public override string ToString() => ToString("F2");
        internal string ToString(string format)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return "(" + x.ToString(format, c) + ", " + y.ToString(format, c) + ", " + z.ToString(format, c) + ")";
        }
    }

    internal struct Quaternion : IEquatable<Quaternion>
    {
        internal float x, y, z, w;

        internal Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator Quaternion(U.Quaternion q) => Unsafe.As<U.Quaternion, Quaternion>(ref q);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator U.Quaternion(Quaternion q) => Unsafe.As<Quaternion, U.Quaternion>(ref q);

        internal static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);

        public static Quaternion operator *(Quaternion a, Quaternion b) => new Quaternion(
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
            a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x,
            a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        public static Quaternion operator *(U.Quaternion a, Quaternion b) => (Quaternion)a * b;
        public static Quaternion operator *(Quaternion a, U.Quaternion b) => a * (Quaternion)b;

        public static Vector3 operator *(Quaternion q, Vector3 p)
        {
            float x = q.x * 2f, y = q.y * 2f, z = q.z * 2f;
            float xx = q.x * x, yy = q.y * y, zz = q.z * z, xy = q.x * y, xz = q.x * z, yz = q.y * z, wx = q.w * x, wy = q.w * y, wz = q.w * z;
            return new Vector3(
                (1f - (yy + zz)) * p.x + (xy - wz) * p.y + (xz + wy) * p.z,
                (xy + wz) * p.x + (1f - (xx + zz)) * p.y + (yz - wx) * p.z,
                (xz - wy) * p.x + (yz + wx) * p.y + (1f - (xx + yy)) * p.z);
        }
        public static Vector3 operator *(Quaternion q, U.Vector3 p) => q * (Vector3)p;

        public static bool operator ==(Quaternion a, Quaternion b) => Dot(a, b) > 0.999999f;
        public static bool operator !=(Quaternion a, Quaternion b) => !(a == b);
        public bool Equals(Quaternion o) => x == o.x && y == o.y && z == o.z && w == o.w;
        public override bool Equals(object o) => o is Quaternion q && Equals(q);
        public override int GetHashCode() => HashCode.Combine(x, y, z, w);

        internal static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
        internal Quaternion normalized
        {
            get
            {
                float m = MathF.Sqrt(Dot(this, this));
                return m < float.Epsilon ? identity : new Quaternion(x / m, y / m, z / m, w / m);
            }
        }
        internal static Quaternion Inverse(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);
        internal static float Angle(Quaternion a, Quaternion b)
        {
            float d = Mathf.Min(Math.Abs(Dot(a, b)), 1f);
            return d > 0.999999f ? 0f : MathF.Acos(d) * 2f * 57.29578f;
        }
        internal static Quaternion AngleAxis(float degrees, Vector3 axis)
        {
            float m = axis.magnitude;
            if (!(m > 1E-06f)) return identity;
            float half = degrees * Mathf.Deg2Rad * 0.5f, s = MathF.Sin(half) / m;
            return new Quaternion(s * axis.x, s * axis.y, s * axis.z, MathF.Cos(half));
        }
        internal static Quaternion Lerp(Quaternion a, Quaternion b, float t)
        {
            t = Mathf.Clamp01(t);
            float s = Dot(a, b) < 0f ? -1f : 1f, r = 1f - t;
            return new Quaternion(a.x * r + b.x * s * t, a.y * r + b.y * s * t, a.z * r + b.z * s * t, a.w * r + b.w * s * t).normalized;
        }
        internal static Quaternion Slerp(Quaternion a, Quaternion b, float t)
        {
            t = Mathf.Clamp01(t);
            float d = Dot(a, b);
            if (d < 0f)
            {
                d = -d;
                b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            }
            if (d >= 0.95f) return Lerp(a, b, t);
            float angle = MathF.Acos(d), over = 1f / MathF.Sin(angle), p = MathF.Sin(angle * (1f - t)) * over, q = MathF.Sin(angle * t) * over;
            return new Quaternion(a.x * p + b.x * q, a.y * p + b.y * q, a.z * p + b.z * q, a.w * p + b.w * q);
        }
        internal static Quaternion RotateTowards(Quaternion from, Quaternion to, float degrees)
        {
            float a = Angle(from, to);
            return a == 0f ? to : Slerp(from, to, Mathf.Min(1f, degrees / a));
        }

        internal static Quaternion Euler(float x, float y, float z) => U.Quaternion.Euler(x, y, z);
        internal static Quaternion Euler(Vector3 v) => U.Quaternion.Euler(v);
        internal static Quaternion LookRotation(Vector3 forward) => U.Quaternion.LookRotation(forward);
        internal static Quaternion LookRotation(Vector3 forward, Vector3 up) => U.Quaternion.LookRotation(forward, up);
        internal static Quaternion FromToRotation(Vector3 from, Vector3 to) => U.Quaternion.FromToRotation(from, to);
        internal Vector3 eulerAngles => ((U.Quaternion)this).eulerAngles;
        internal void ToAngleAxis(out float angle, out Vector3 axis)
        {
            ((U.Quaternion)this).ToAngleAxis(out angle, out U.Vector3 a);
            axis = a;
        }

        public override string ToString()
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return "(" + x.ToString("F5", c) + ", " + y.ToString("F5", c) + ", " + z.ToString("F5", c) + ", " + w.ToString("F5", c) + ")";
        }
    }

    /// <summary>Unity's matrix (stored by columns); only positions and directions are moved with it here.</summary>
    internal struct Matrix4x4
    {
        internal float m00, m10, m20, m30, m01, m11, m21, m31, m02, m12, m22, m32, m03, m13, m23, m33;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator Matrix4x4(U.Matrix4x4 m) => Unsafe.As<U.Matrix4x4, Matrix4x4>(ref m);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator U.Matrix4x4(Matrix4x4 m) => Unsafe.As<Matrix4x4, U.Matrix4x4>(ref m);

        internal static Matrix4x4 identity => new Matrix4x4 { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f };

        internal static Matrix4x4 TRS(Vector3 p, Quaternion q, Vector3 s)
        {
            Vector3 a = q * new Vector3(s.x, 0f, 0f), b = q * new Vector3(0f, s.y, 0f), c = q * new Vector3(0f, 0f, s.z);
            return new Matrix4x4
            {
                m00 = a.x, m10 = a.y, m20 = a.z, m01 = b.x, m11 = b.y, m21 = b.z, m02 = c.x, m12 = c.y, m22 = c.z,
                m03 = p.x, m13 = p.y, m23 = p.z, m33 = 1f,
            };
        }

        public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b) => new Matrix4x4
        {
            m00 = a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20 + a.m03 * b.m30,
            m01 = a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21 + a.m03 * b.m31,
            m02 = a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22 + a.m03 * b.m32,
            m03 = a.m00 * b.m03 + a.m01 * b.m13 + a.m02 * b.m23 + a.m03 * b.m33,
            m10 = a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20 + a.m13 * b.m30,
            m11 = a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21 + a.m13 * b.m31,
            m12 = a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22 + a.m13 * b.m32,
            m13 = a.m10 * b.m03 + a.m11 * b.m13 + a.m12 * b.m23 + a.m13 * b.m33,
            m20 = a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20 + a.m23 * b.m30,
            m21 = a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21 + a.m23 * b.m31,
            m22 = a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22 + a.m23 * b.m32,
            m23 = a.m20 * b.m03 + a.m21 * b.m13 + a.m22 * b.m23 + a.m23 * b.m33,
            m30 = a.m30 * b.m00 + a.m31 * b.m10 + a.m32 * b.m20 + a.m33 * b.m30,
            m31 = a.m30 * b.m01 + a.m31 * b.m11 + a.m32 * b.m21 + a.m33 * b.m31,
            m32 = a.m30 * b.m02 + a.m31 * b.m12 + a.m32 * b.m22 + a.m33 * b.m32,
            m33 = a.m30 * b.m03 + a.m31 * b.m13 + a.m32 * b.m23 + a.m33 * b.m33,
        };
        public static Matrix4x4 operator *(Matrix4x4 a, U.Matrix4x4 b) => a * (Matrix4x4)b;
        public static Matrix4x4 operator *(U.Matrix4x4 a, Matrix4x4 b) => (Matrix4x4)a * b;

        internal Vector3 MultiplyPoint3x4(Vector3 p) => new Vector3(
            m00 * p.x + m01 * p.y + m02 * p.z + m03, m10 * p.x + m11 * p.y + m12 * p.z + m13, m20 * p.x + m21 * p.y + m22 * p.z + m23);
        internal Vector3 MultiplyVector(Vector3 p) => new Vector3(
            m00 * p.x + m01 * p.y + m02 * p.z, m10 * p.x + m11 * p.y + m12 * p.z, m20 * p.x + m21 * p.y + m22 * p.z);
        internal Matrix4x4 inverse => ((U.Matrix4x4)this).inverse;
    }
}
