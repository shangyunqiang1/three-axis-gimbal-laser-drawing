using System.Text;

namespace LaserDrawing.Device.ZMotion;

/// <summary>Minimal native SDK seam. Tests use this interface; production uses <see cref="ZMotionNative"/>.</summary>
public interface IZMotionNative
{
    int OpenEth(string ipAddress, out IntPtr handle);
    int Close(IntPtr handle);
    int GetMpos(IntPtr handle, int axis, ref float value);
    int GetDpos(IntPtr handle, int axis, ref float value);
    int GetVpSpeed(IntPtr handle, int axis, ref float value);
    int GetIfIdle(IntPtr handle, int axis, ref int value);
    int GetAxisStatus(IntPtr handle, int axis, ref int value);
    int GetIn(IntPtr handle, int input, ref uint value);
    int GetOp(IntPtr handle, int output, ref uint value);
    int SetOp(IntPtr handle, int output, uint value);
    int GetRemainLineBuffer(IntPtr handle, int axis, ref int value);
    int GetMovesBuffered(IntPtr handle, int axis, ref int value);
    int GetVectorBuffered(IntPtr handle, int axis, ref float value);
    int GetTable(IntPtr handle, int start, int count, float[] values);
    int SetTable(IntPtr handle, int start, int count, float[] values);
    int MoveOp(IntPtr handle, int axis, int output, int value);
    int MoveDelay(IntPtr handle, int axis, int timeMs);
    int MoveAbs(IntPtr handle, int axisCount, int[] axes, float[] positions);
    int MoveAbsSp(IntPtr handle, int axisCount, int[] axes, float[] positions);
    int MovePara(IntPtr handle, uint baseAxis, string parameterName, uint axis, float value);
    int SetMerge(IntPtr handle, int axis, int value);
    int SetForceSpeed(IntPtr handle, int axis, float value);
    int SetStartMoveSpeed(IntPtr handle, int axis, float value);
    int SetEndMoveSpeed(IntPtr handle, int axis, float value);
    int MovePause(IntPtr handle, int axis, int mode);
    int MoveResume(IntPtr handle, int axis);
    int SingleCancel(IntPtr handle, int axis, int mode);
    int SetSpeed(IntPtr handle, int axis, float speed);
    int SetUnits(IntPtr handle, int axis, float units);
    int SetAccel(IntPtr handle, int axis, float accel);
    int SetDecel(IntPtr handle, int axis, float decel);
    int SetSramp(IntPtr handle, int axis, float sramp);
    int SetFastDec(IntPtr handle, int axis, float fastDecel);
    int SetFsLimit(IntPtr handle, int axis, float limit);
    int SetRsLimit(IntPtr handle, int axis, float limit);
    int SetDatumIn(IntPtr handle, int axis, int input);
    int SetFwdIn(IntPtr handle, int axis, int input);
    int SetRevIn(IntPtr handle, int axis, int input);
    int SetAlmIn(IntPtr handle, int axis, int input);
    int SetAxisEnable(IntPtr handle, int axis, int enabled);
    int GetAxisEnable(IntPtr handle, int axis, ref int enabled);
    int SetCreep(IntPtr handle, int axis, float creep);
    int DirectCommand(IntPtr handle, string command, StringBuilder response, int responseCapacity);
    int SingleDatum(IntPtr handle, int axis, int mode);
    int SetDatumOffpos(IntPtr handle, uint axis, float offset);
    int GetDatumOffpos(IntPtr handle, uint axis, ref float offset);
    int BusDatum(IntPtr handle, uint axis, uint mode);
    int GetBusHomeStatus(IntPtr handle, uint axis, ref uint status);
    int GetBusHomeStatus2(IntPtr handle, uint axis, ref uint status);
    int SingleVmove(IntPtr handle, int axis, int direction);
    int SingleMoveAbs(IntPtr handle, int axis, float position);
    int SingleMove(IntPtr handle, int axis, float distance);
}
