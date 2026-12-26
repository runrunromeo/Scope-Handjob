namespace ScopeHandjob
{
    /// <summary>
    /// SPT 5.0: one go a frame. The game's arm step runs once for you and once more for every bot (src/Arms.cs); this lets
    /// through only the first run of a frame that comes after your own arms were queued, which is the one that solves them.
    /// </summary>
    internal struct FrameGate
    {
        private bool any;
        private int last;

        /// <summary>This frame's go has been had.</summary>
        internal bool Done(int frame) => any && last == frame;

        /// <summary>Takes this frame's go, if the arms were queued in this frame.</summary>
        internal bool Take(int frame, int queuedFrame)
        {
            if (queuedFrame != frame || Done(frame)) return false;
            any = true;
            last = frame;
            return true;
        }
    }
}
