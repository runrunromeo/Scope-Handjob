using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

namespace ScopeHandjob
{
    /// <summary>
    /// The first press after a game start used to cost one frame of about 0.1 s: code is made ready the first time it is used, and
    /// the first press uses hundreds of methods at once. So it is made ready beforehand, a little every frame: nothing of it
    /// runs, no hand moves. On SPT 5.0 most of the time goes into the stand-ins for the game's
    /// objects (every kind looks up all its methods the first time one is touched), so these follow as a second part. That part waits for
    /// a gun in your hands: by then the game itself has started all those kinds, and nothing is started before its time.
    /// </summary>
    internal static class Warmup
    {
        private const double Slice = 1.5; // ms a frame
        private const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly ErrorGate errors = new ErrorGate("getting ready before the first press");
        private static IEnumerator<bool> work;
        private static int stage, items, frames;
        private static double spent, longest; // ms

        /// <summary>Plugin.Update, every frame until all is done.</summary>
        internal static void Tick()
        {
            if (stage > 2 || !Settings.Active) return;
            if (work == null)
            {
                if (stage > 0 && !HandDriver.GunInHands) return;
                work = stage == 0 ? Compile() : stage == 1 ? Register() : HandDriver.LookOnce();
            }
            long from = Stopwatch.GetTimestamp();
            double ms = 0;
            bool more = true;
            try
            {
                while (more && ms < Slice)
                {
                    more = work.MoveNext();
                    items++;
                    ms = (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;
                }
            }
            catch (Exception error)
            {
                more = false; // the rest gets ready when it is used, as before
                errors.Fault(error);
            }
            frames++;
            spent += ms;
            longest = Math.Max(longest, ms);
            if (more) return;
            HandDriver.Log($"ready beforehand, part {stage + 1}: {items} steps, {spent:0} ms over {frames} frames, at most {longest:0.0} ms in one");
            work = null;
            stage++;
            items = frames = 0;
            spent = longest = 0;
        }

        /// <summary>The mod's own methods.</summary>
        private static IEnumerable<MethodBase> Own()
        {
            foreach (Type t in typeof(Warmup).Assembly.GetTypes())
            {
                if (t.ContainsGenericParameters) continue;
                foreach (MethodInfo m in t.GetMethods(All)) yield return m;
                foreach (ConstructorInfo c in t.GetConstructors(All & ~BindingFlags.Static)) yield return c;
            }
        }

        private static readonly HashSet<MethodBase> called = new HashSet<MethodBase>();
        private static readonly HashSet<Type> kinds = new HashSet<Type>();

        /// <summary>Part 1, from the game start on: the mod's own methods, what they call, and the start code of the kinds of objects they touch.</summary>
        private static IEnumerator<bool> Compile()
        {
            foreach (MethodBase m in Own())
            {
                Prepare(m);
                NoteCalls(m);
                yield return true;
            }
            foreach (MethodBase m in called)
            {
                Prepare(m);
                yield return true;
            }
            foreach (Type t in kinds)
            {
                if (t.TypeInitializer != null) Prepare(t.TypeInitializer);
                yield return true;
            }
            called.Clear();
        }

        private static void Prepare(MethodBase m)
        {
            try
            {
                if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) return;
                var types = new List<RuntimeTypeHandle>();
                if (m.DeclaringType.IsGenericType) foreach (Type t in m.DeclaringType.GetGenericArguments()) types.Add(t.TypeHandle);
                if (m.IsGenericMethod) foreach (Type t in m.GetGenericArguments()) types.Add(t.TypeHandle);
                RuntimeHelpers.PrepareMethod(m.MethodHandle, types.Count > 0 ? types.ToArray() : null);
            }
            catch (Exception)
            {
                // this one gets ready when it is used
            }
        }

        /// <summary>The methods this one calls and the kinds of game objects in them.</summary>
        private static void NoteCalls(MethodBase m)
        {
            byte[] code;
            try
            {
                code = m.IsAbstract || m.ContainsGenericParameters ? null : m.GetMethodBody()?.GetILAsByteArray();
            }
            catch (Exception)
            {
                return;
            }
            if (code == null) return;
            for (int i = 0; i + 4 < code.Length; i++)
            {
                if (code[i] != 0x28 && code[i] != 0x6F && code[i] != 0x73) continue; // call, callvirt, newobj; the same byte elsewhere names nothing
                try
                {
                    MethodBase c = m.Module.ResolveMethod(BitConverter.ToInt32(code, i + 1), m.DeclaringType.IsGenericType ? m.DeclaringType.GetGenericArguments() : null,
                        m.IsGenericMethod ? m.GetGenericArguments() : null);
                    if (c == null || c.ContainsGenericParameters) continue;
                    if (c.Module != m.Module) called.Add(c);
                    NoteKind(c.DeclaringType);
                    if (c is MethodInfo info) NoteKind(info.ReturnType);
                    foreach (ParameterInfo p in c.GetParameters()) NoteKind(p.ParameterType);
                    if (c.IsGenericMethod) foreach (Type t in c.GetGenericArguments()) NoteKind(t);
                }
                catch (Exception)
                {
                    // not a call
                }
            }
        }

        private static void NoteKind(Type t)
        {
            if (t == null || t.ContainsGenericParameters) return;
            if (t.HasElementType) t = t.GetElementType(); // ref / out / array
            if (typeof(Il2CppObjectBase).IsAssignableFrom(t) && t != typeof(Il2CppObjectBase) || t.IsValueType && !t.IsPrimitive && t.TypeInitializer != null) kinds.Add(t);
            if (t.IsGenericType) foreach (Type part in t.GetGenericArguments()) NoteKind(part);
        }

        /// <summary>Part 2, once a gun is in your hands: each kind of object looked up once, with the piece that makes its stand-ins.</summary>
        private static IEnumerator<bool> Register()
        {
            Type store = typeof(Il2CppObjectBase).GetNestedType("InitializerStore`1", BindingFlags.NonPublic | BindingFlags.Public);
            foreach (Type t in kinds)
            {
                try
                {
                    RuntimeHelpers.RunClassConstructor(t.TypeHandle);
                    RuntimeHelpers.RunClassConstructor(typeof(Il2CppClassPointerStore<>).MakeGenericType(t).TypeHandle);
                }
                catch (Exception error)
                {
                    HandDriver.Log($"not ready beforehand: {t.FullName}: {(error.InnerException ?? error).Message}"); // looked up when it is used
                }
                yield return true;
                if (store == null || t.IsAbstract || t.IsValueType) continue;
                try
                {
                    object make = store.MakeGenericType(t).GetProperty("Initializer", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
                    if (make is Delegate d) RuntimeHelpers.PrepareDelegate(d);
                }
                catch (Exception)
                {
                    // made when it is used
                }
                yield return true;
            }
            kinds.Clear();
        }
    }
}
