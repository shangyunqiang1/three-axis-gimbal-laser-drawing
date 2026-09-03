using LaserDrawing.Device.Simulator;

await using var controller = new SimulatedMotionController();
var identity = await controller.ConnectAsync(CancellationToken.None);
var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
Console.WriteLine($"{identity.ControllerModel} | firmware {identity.Firmware} | buffer {identity.BufferCapacity}");
Console.WriteLine($"Connection={snapshot.Connection}; homed={snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed}; TTL={snapshot.Laser}");
Console.WriteLine("Hardware probe uses the safe simulator. Attach a real ZMotion adapter only after P0 HIL verification.");
