using HslCommunication;
using HslCommunication.Core;

namespace Xbr.Communication;

/// <summary>Window-local sampling. Do not reset the DLL's process-wide counter.</summary>
public sealed class HslRuntimeCounters
{
    private long previous = Interlocked.Read(ref HslTimeOut.TimeoutDealCount);

    public (long Checked, long Processed, long Locks, long Waiting) Sample()
    {
        long current = Interlocked.Read(ref HslTimeOut.TimeoutDealCount);
        long delta = current - previous;
        previous = current;
        return (HslTimeOut.TimeOutCheckCount, delta >= 0 ? delta : current,
            SimpleHybirdLock.SimpleHybirdLockCount, SimpleHybirdLock.SimpleHybirdLockWaitCount);
    }
}
