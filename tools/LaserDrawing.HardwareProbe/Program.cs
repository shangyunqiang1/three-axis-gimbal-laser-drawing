using LaserDrawing.Device.ZMotion;

await using var controller = new ZMotionController(ZMotionOptions.LoadDefault());
var identity = await controller.ConnectAsync(CancellationToken.None);
var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
Console.WriteLine($"{identity.ControllerModel} | firmware {identity.Firmware} | buffer {identity.BufferCapacity}");
Console.WriteLine($"Connection={snapshot.Connection}; homed={snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed}; TTL={snapshot.Laser}");
Console.WriteLine($"X={snapshot.X.Position.X.Value:F3} mm, A={snapshot.A.Position.A.Value:F3}°, B={snapshot.B.Position.B.Value:F3}°");
Console.WriteLine("Probe is read-only after its connect-time TTL OFF request; it does not issue motion commands.");
