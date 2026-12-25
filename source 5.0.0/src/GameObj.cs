using EFT;
using Il2CppInterop.Runtime.InteropTypes;

namespace ScopeHandjob
{
    /// <summary>
    /// SPT 5.0 only. Game objects reach a mod through small stand-ins: the same game object can have two of them, so they are
    /// compared by the address inside; and a ScopeState, a plain value in 4.1.6, is an object now, so copying a list of them
    /// has to copy each one too (changing the copy would change the original otherwise).
    /// </summary>
    internal static class GameObj
    {
        /// <summary>The same game object (or both none).</summary>
        internal static bool Same(object a, object b)
        {
            if (a is null || b is null) return a is null && b is null;
            return ReferenceEquals(a, b) || (a is Il2CppObjectBase x && b is Il2CppObjectBase y && x.Pointer == y.Pointer);
        }

        internal static ScopeState[] Copy(ScopeState[] states)
        {
            var copy = new ScopeState[states.Length];
            for (int i = 0; i < copy.Length; i++) copy[i] = states[i]?.Clone();
            return copy;
        }
    }
}
