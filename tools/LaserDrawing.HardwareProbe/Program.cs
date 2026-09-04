using LaserDrawing.Device.ZMotion;

await using var controller = new ZMotionController(ZMotionOptions.LoadDefault());
var identity = await controller.ConnectAsync(CancellationToken.None);
var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
Console.WriteLine($"{identity.ControllerModel} | firmware {identity.Firmware} | buffer {identity.BufferCapacity}");
Console.WriteLine($"Connection={snapshot.Connection}; homed={snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed}; TTL={snapshot.Laser}");
Console.WriteLine($"X={snapshot.X.Position.X.Value:F3} mm, A={snapshot.A.Position.A.Value:F3}°, B={snapshot.B.Position.B.Value:F3}°");
Console.WriteLine($"X inputs: {FormatInputs(snapshot.X.Inputs)}");
Console.WriteLine($"A inputs: {FormatInputs(snapshot.A.Inputs)}");
Console.WriteLine($"B inputs: {FormatInputs(snapshot.B.Inputs)}");
Console.WriteLine("Probe is read-only after its connect-time TTL OFF request; it does not issue motion commands.");

static string FormatInputs(LaserDrawing.Device.AxisInputs? inputs) => inputs is null
    ? "not mapped"
    : $"datum={Format(inputs.Datum)}, fwd={Format(inputs.ForwardLimit)}, rev={Format(inputs.ReverseLimit)}, alarm={Format(inputs.Alarm)}";

static string Format(bool? value) => value switch { true => "active", false => "inactive", _ => "not-mapped" };
