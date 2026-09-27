using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace LaserDrawing.Device.ZMotion;

/// <summary>Exact x64 StdCall bindings used by the ZMotion zauxdll SDK.</summary>
public sealed class ZMotionNative : IZMotionNative
{
    private const string LibraryName = "zauxdll.dll";
    private static readonly object ResolverGate = new();
    private static string? _libraryPath;
    private static bool _resolverInstalled;

    public static string BundledLibraryPath => Path.Combine(AppContext.BaseDirectory, LibraryName);

    public static void ConfigureLibraryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!File.Exists(path)) throw new FileNotFoundException("找不到配置的 zauxdll.dll。", path);
        lock (ResolverGate)
        {
            var fullPath = Path.GetFullPath(path);
            if (_resolverInstalled && !string.Equals(_libraryPath, fullPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("同一进程只能加载一个版本的 zauxdll.dll。");
            _libraryPath = fullPath;
            if (_resolverInstalled) return;
            NativeLibrary.SetDllImportResolver(typeof(ZMotionNative).Assembly, Resolve);
            _resolverInstalled = true;
        }
    }

    private static IntPtr Resolve(string libraryName, Assembly _, DllImportSearchPath? __)
        => string.Equals(libraryName, LibraryName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(_libraryPath)
            ? NativeLibrary.Load(_libraryPath)
            : IntPtr.Zero;

    public int OpenEth(string ipAddress, out IntPtr handle) => NativeOpenEth(ipAddress, out handle);
    public int Close(IntPtr handle) => NativeClose(handle);
    public int GetMpos(IntPtr handle, int axis, ref float value) => NativeGetMpos(handle, axis, ref value);
    public int GetDpos(IntPtr handle, int axis, ref float value) => NativeGetDpos(handle, axis, ref value);
    public int GetVpSpeed(IntPtr handle, int axis, ref float value) => NativeGetVpSpeed(handle, axis, ref value);
    public int GetIfIdle(IntPtr handle, int axis, ref int value) => NativeGetIfIdle(handle, axis, ref value);
    public int GetAxisStatus(IntPtr handle, int axis, ref int value) => NativeGetAxisStatus(handle, axis, ref value);
    public int GetIn(IntPtr handle, int input, ref uint value) => NativeGetIn(handle, input, ref value);
    public int GetOp(IntPtr handle, int output, ref uint value) => NativeGetOp(handle, output, ref value);
    public int SetOp(IntPtr handle, int output, uint value) => NativeSetOp(handle, output, value);
    public int GetRemainLineBuffer(IntPtr handle, int axis, ref int value) => NativeGetRemainLineBuffer(handle, axis, ref value);
    public int GetMovesBuffered(IntPtr handle, int axis, ref int value) => NativeGetMovesBuffered(handle, axis, ref value);
    public int GetVectorBuffered(IntPtr handle, int axis, ref float value) => NativeGetVectorBuffered(handle, axis, ref value);
    public int GetTable(IntPtr handle, int start, int count, float[] values) => NativeGetTable(handle, start, count, values);
    public int SetTable(IntPtr handle, int start, int count, float[] values) => NativeSetTable(handle, start, count, values);
    public int MoveOp(IntPtr handle, int axis, int output, int value) => NativeMoveOp(handle, axis, output, value);
    public int MoveDelay(IntPtr handle, int axis, int timeMs) => NativeMoveDelay(handle, axis, timeMs);
    public int MoveAbs(IntPtr handle, int axisCount, int[] axes, float[] positions) => NativeMoveAbs(handle, axisCount, axes, positions);
    public int MoveAbsSp(IntPtr handle, int axisCount, int[] axes, float[] positions) => NativeMoveAbsSp(handle, axisCount, axes, positions);
    public int MovePara(IntPtr handle, uint baseAxis, string parameterName, uint axis, float value) => NativeMovePara(handle, baseAxis, parameterName, axis, value);
    public int SetMerge(IntPtr handle, int axis, int value) => NativeSetMerge(handle, axis, value);
    public int SetForceSpeed(IntPtr handle, int axis, float value) => NativeSetForceSpeed(handle, axis, value);
    public int SetStartMoveSpeed(IntPtr handle, int axis, float value) => NativeSetStartMoveSpeed(handle, axis, value);
    public int SetEndMoveSpeed(IntPtr handle, int axis, float value) => NativeSetEndMoveSpeed(handle, axis, value);
    public int MovePause(IntPtr handle, int axis, int mode) => NativeMovePause(handle, axis, mode);
    public int MoveResume(IntPtr handle, int axis) => NativeMoveResume(handle, axis);
    public int SingleCancel(IntPtr handle, int axis, int mode) => NativeSingleCancel(handle, axis, mode);
    public int SetSpeed(IntPtr handle, int axis, float speed) => NativeSetSpeed(handle, axis, speed);
    public int SetUnits(IntPtr handle, int axis, float units) => NativeSetUnits(handle, axis, units);
    public int SetAccel(IntPtr handle, int axis, float accel) => NativeSetAccel(handle, axis, accel);
    public int SetDecel(IntPtr handle, int axis, float decel) => NativeSetDecel(handle, axis, decel);
    public int SetSramp(IntPtr handle, int axis, float sramp) => NativeSetSramp(handle, axis, sramp);
    public int SetFastDec(IntPtr handle, int axis, float fastDecel) => NativeSetFastDec(handle, axis, fastDecel);
    public int SetFsLimit(IntPtr handle, int axis, float limit) => NativeSetFsLimit(handle, axis, limit);
    public int SetRsLimit(IntPtr handle, int axis, float limit) => NativeSetRsLimit(handle, axis, limit);
    public int SetDatumIn(IntPtr handle, int axis, int input) => NativeSetDatumIn(handle, axis, input);
    public int SetFwdIn(IntPtr handle, int axis, int input) => NativeSetFwdIn(handle, axis, input);
    public int SetRevIn(IntPtr handle, int axis, int input) => NativeSetRevIn(handle, axis, input);
    public int SetAlmIn(IntPtr handle, int axis, int input) => NativeSetAlmIn(handle, axis, input);
    public int SetAxisEnable(IntPtr handle, int axis, int enabled) => NativeSetAxisEnable(handle, axis, enabled);
    public int GetAxisEnable(IntPtr handle, int axis, ref int enabled) => NativeGetAxisEnable(handle, axis, ref enabled);
    public int SetCreep(IntPtr handle, int axis, float creep) => NativeSetCreep(handle, axis, creep);
    public int DirectCommand(IntPtr handle, string command, StringBuilder response, int responseCapacity) => NativeDirectCommand(handle, command, response, responseCapacity);
    public int SingleDatum(IntPtr handle, int axis, int mode) => NativeSingleDatum(handle, axis, mode);
    public int SetDatumOffpos(IntPtr handle, uint axis, float offset) => NativeSetDatumOffpos(handle, axis, offset);
    public int GetDatumOffpos(IntPtr handle, uint axis, ref float offset) => NativeGetDatumOffpos(handle, axis, ref offset);
    public int BusDatum(IntPtr handle, uint axis, uint mode) => NativeBusDatum(handle, axis, mode);
    public int GetBusHomeStatus(IntPtr handle, uint axis, ref uint status) => NativeGetBusHomeStatus(handle, axis, ref status);
    public int GetBusHomeStatus2(IntPtr handle, uint axis, ref uint status) => NativeGetBusHomeStatus2(handle, axis, ref status);
    public int SingleVmove(IntPtr handle, int axis, int direction) => NativeSingleVmove(handle, axis, direction);
    public int SingleMoveAbs(IntPtr handle, int axis, float position) => NativeSingleMoveAbs(handle, axis, position);
    public int SingleMove(IntPtr handle, int axis, float distance) => NativeSingleMove(handle, axis, distance);

    [DllImport(LibraryName, EntryPoint = "ZAux_OpenEth", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeOpenEth(string ipAddress, out IntPtr handle);
    [DllImport(LibraryName, EntryPoint = "ZAux_Close", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeClose(IntPtr handle);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetMpos", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetMpos(IntPtr handle, int axis, ref float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetDpos", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetDpos(IntPtr handle, int axis, ref float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetVpSpeed", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetVpSpeed(IntPtr handle, int axis, ref float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetIfIdle", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetIfIdle(IntPtr handle, int axis, ref int value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetAxisStatus", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetAxisStatus(IntPtr handle, int axis, ref int value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetIn", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetIn(IntPtr handle, int input, ref uint value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetOp", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetOp(IntPtr handle, int output, ref uint value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetOp", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetOp(IntPtr handle, int output, uint value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetRemain_LineBuffer", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetRemainLineBuffer(IntPtr handle, int axis, ref int value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetMovesBuffered", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetMovesBuffered(IntPtr handle, int axis, ref int value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetVectorBuffered", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetVectorBuffered(IntPtr handle, int axis, ref float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetTable", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetTable(IntPtr handle, int start, int count, float[] values);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetTable", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetTable(IntPtr handle, int start, int count, float[] values);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_MoveOp", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeMoveOp(IntPtr handle, int axis, int output, int value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_MoveDelay", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeMoveDelay(IntPtr handle, int axis, int timeMs);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_MoveAbs", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeMoveAbs(IntPtr handle, int axisCount, int[] axes, float[] positions);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_MoveAbsSp", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeMoveAbsSp(IntPtr handle, int axisCount, int[] axes, float[] positions);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_MovePara", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeMovePara(IntPtr handle, uint baseAxis, string parameterName, uint axis, float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetMerge", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetMerge(IntPtr handle, int axis, int value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetForceSpeed", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetForceSpeed(IntPtr handle, int axis, float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetStartMoveSpeed", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetStartMoveSpeed(IntPtr handle, int axis, float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetEndMoveSpeed", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetEndMoveSpeed(IntPtr handle, int axis, float value);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_MovePause", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeMovePause(IntPtr handle, int axis, int mode);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_MoveResume", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeMoveResume(IntPtr handle, int axis);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_Single_Cancel", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSingleCancel(IntPtr handle, int axis, int mode);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetSpeed", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetSpeed(IntPtr handle, int axis, float speed);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetUnits", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetUnits(IntPtr handle, int axis, float units);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetAccel", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetAccel(IntPtr handle, int axis, float accel);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetDecel", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetDecel(IntPtr handle, int axis, float decel);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetSramp", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetSramp(IntPtr handle, int axis, float sramp);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetFastDec", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetFastDec(IntPtr handle, int axis, float fastDecel);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetFsLimit", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetFsLimit(IntPtr handle, int axis, float limit);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetRsLimit", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetRsLimit(IntPtr handle, int axis, float limit);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetDatumIn", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetDatumIn(IntPtr handle, int axis, int input);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetFwdIn", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetFwdIn(IntPtr handle, int axis, int input);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetRevIn", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetRevIn(IntPtr handle, int axis, int input);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetAlmIn", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetAlmIn(IntPtr handle, int axis, int input);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetAxisEnable", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetAxisEnable(IntPtr handle, int axis, int enabled);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_GetAxisEnable", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetAxisEnable(IntPtr handle, int axis, ref int enabled);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_SetCreep", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetCreep(IntPtr handle, int axis, float creep);
    [DllImport(LibraryName, EntryPoint = "ZAux_DirectCommand", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeDirectCommand(IntPtr handle, string command, StringBuilder response, int responseCapacity);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_Single_Datum", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSingleDatum(IntPtr handle, int axis, int mode);
    [DllImport(LibraryName, EntryPoint = "ZAux_BusCmd_SetDatumOffpos", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSetDatumOffpos(IntPtr handle, uint axis, float offset);
    [DllImport(LibraryName, EntryPoint = "ZAux_BusCmd_GetDatumOffpos", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetDatumOffpos(IntPtr handle, uint axis, ref float offset);
    [DllImport(LibraryName, EntryPoint = "ZAux_BusCmd_Datum", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeBusDatum(IntPtr handle, uint axis, uint mode);
    [DllImport(LibraryName, EntryPoint = "ZAux_BusCmd_GetHomeStatus", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetBusHomeStatus(IntPtr handle, uint axis, ref uint status);
    [DllImport(LibraryName, EntryPoint = "ZAux_BusCmd_GetHomeStatus2", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeGetBusHomeStatus2(IntPtr handle, uint axis, ref uint status);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_Single_Vmove", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSingleVmove(IntPtr handle, int axis, int direction);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_Single_MoveAbs", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSingleMoveAbs(IntPtr handle, int axis, float position);
    [DllImport(LibraryName, EntryPoint = "ZAux_Direct_Single_Move", CallingConvention = CallingConvention.StdCall)]
    private static extern int NativeSingleMove(IntPtr handle, int axis, float distance);
}
