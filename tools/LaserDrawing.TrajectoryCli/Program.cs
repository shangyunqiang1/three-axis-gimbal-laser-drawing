using LaserDrawing.Domain;

var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "demo-dh-v1");
var recipe = new Recipe("demo-approved-v1", 120, .2);
var planner = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default));
var plan = planner.Plan([new(new(-120), new(-80)), new(new(120), new(-80)), new(new(0), new(100)), new(new(-120), new(-80))], setup, recipe);
Console.WriteLine($"Plan={plan.Id}; hash={plan.Hash}; blocks={plan.Blocks.Count}; estimated={plan.EstimatedDuration.TotalSeconds:F2}s");
