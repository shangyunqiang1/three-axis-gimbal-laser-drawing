namespace LaserDrawing.Device.ZMotion;

/// <summary>Minimal native SDK seam. Tests use this interface; production uses <see cref="ZMotionNative"/>.</summary>
public interface IZMotionNative
{
    int OpenEth(string ipAddress, out IntPtr handle);
    int Close(IntPtr handle);
    int GetMpos(IntPtr handle, int axis, ref float value);
    int GetIfIdle(IntPtr handle, int axis, ref int value);
    int GetAxisStatus(IntPtr handle, int axis, ref int value);
    int GetOp(IntPtr handle, int output, ref uint value);
    int SetOp(IntPtr handle, int output, uint value);
    int GetRemainLineBuffer(IntPtr handle, int axis, ref int value);
    int MoveOp(IntPtr handle, int axis, int output, int value);
    int MoveAbs(IntPtr handle, int axisCount, int[] axes, float[] positions);
    int MoveResume(IntPtr handle, int axis);
    int SingleCancel(IntPtr handle, int axis, int mode);
}
