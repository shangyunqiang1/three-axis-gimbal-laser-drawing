using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Xml.Linq;
using LaserDrawing.App;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void All_projects_target_dotnet_8()
    {
        var root = RepositoryRoot();
        var projects = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}doc{Path.DirectorySeparatorChar}",
                StringComparison.OrdinalIgnoreCase));

        foreach (var project in projects)
        {
            var frameworks = XDocument.Load(project).Descendants()
                .Where(element => element.Name.LocalName is "TargetFramework" or "TargetFrameworks")
                .SelectMany(element => element.Value.Split(';', StringSplitOptions.RemoveEmptyEntries));
            Assert.All(frameworks, framework => Assert.StartsWith("net8.0", framework));
        }
    }

    [Fact]
    public void Project_dependencies_point_toward_the_core()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["Domain"] = [],
            ["Device.Abstractions"] = ["Domain"],
            ["Application"] = ["Domain", "Device.Abstractions"],
            ["Import"] = ["Domain", "Application"],
            ["Persistence"] = ["Domain", "Application"],
            ["Diagnostics"] = ["Application"],
            ["Device.ZMotion"] = ["Domain", "Device.Abstractions"],
            ["Device.Simulator"] = ["Domain", "Device.Abstractions"]
        };
        var root = RepositoryRoot();
        foreach (var (project, allowed) in expected)
        {
            var path = Path.Combine(root, "src", $"LaserDrawing.{project}", $"LaserDrawing.{project}.csproj");
            var references = XDocument.Load(path).Descendants("ProjectReference")
                .Select(element => Path.GetFileNameWithoutExtension(element.Attribute("Include")!.Value)
                    .Replace("LaserDrawing.", ""));
            Assert.All(references, reference => Assert.True(allowed.Contains(reference),
                $"{project} must not reference {reference}. Put the contract in the core and inject its implementation."));
        }
    }

    [Theory]
    [InlineData(typeof(PaperSetup))]
    [InlineData(typeof(JobPreparationService))]
    public void Core_assemblies_do_not_depend_on_Wpf_or_storage(Type coreType)
    {
        var forbidden = new[] { "PresentationCore", "PresentationFramework", "WindowsBase", "Microsoft.Data.Sqlite" };
        Assert.DoesNotContain(coreType.Assembly.GetReferencedAssemblies(), reference => forbidden.Contains(reference.Name));
    }

    [Fact]
    public void Presentation_types_use_contracts_and_leave_external_io_to_adapters()
    {
        // Inspect compiled references, including async state machines and closures. Merely removing
        // a using directive or fully qualifying an infrastructure type cannot bypass this guard.
        var compositionRoot = typeof(LaserDrawing.App.App);
        var presentationTypes = typeof(MainWindowViewModel).Assembly.GetTypes()
            .Where(type => !IsNestedWithin(type, compositionRoot));
        foreach (var type in presentationTypes)
        {
            foreach (var field in type.GetFields(AllMembers)) AssertAllowed(field.FieldType, type);
            foreach (var method in type.GetMethods(AllMembers).Cast<MethodBase>().Concat(type.GetConstructors(AllMembers)))
            {
                foreach (var parameter in method.GetParameters()) AssertAllowed(parameter.ParameterType, type);
                if (method is MethodInfo info) AssertAllowed(info.ReturnType, type);
                foreach (var dependency in ReferencedTypes(method)) AssertAllowed(dependency, type);
            }
        }
    }

    private const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static void AssertAllowed(Type dependency, Type owner)
    {
        var assembly = dependency.Assembly.GetName().Name;
        var forbidden = new[] { "LaserDrawing.Import", "LaserDrawing.Persistence", "LaserDrawing.Diagnostics",
            "LaserDrawing.Device.ZMotion", "LaserDrawing.Device.Simulator", "Microsoft.Data.Sqlite" };
        Assert.False(forbidden.Contains(assembly), $"{owner.FullName} depends on implementation {dependency.FullName}.");
        Assert.False(dependency == typeof(File) || dependency == typeof(Directory) || dependency == typeof(FileStream),
            $"{owner.FullName} performs file IO through {dependency.FullName}.");
        if (dependency.HasElementType) AssertAllowed(dependency.GetElementType()!, owner);
        if (dependency.IsGenericType)
            foreach (var argument in dependency.GetGenericArguments()) AssertAllowed(argument, owner);
    }

    private static bool IsNestedWithin(Type type, Type parent) => type == parent ||
        type.DeclaringType is { } declaring && IsNestedWithin(declaring, parent);

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes).GetFields()
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!).ToDictionary(opcode => opcode.Value);

    private static IEnumerable<Type> ReferencedTypes(MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body is null) yield break;
        foreach (var local in body.LocalVariables) yield return local.LocalType;
        var bytes = body.GetILAsByteArray()!;
        for (var offset = 0; offset < bytes.Length;)
        {
            short value = bytes[offset++];
            if (value == 0xfe) value = (short)(0xfe00 | bytes[offset++]);
            var operand = OpCodesByValue[value].OperandType;
            if (operand is OperandType.InlineType or OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok)
            {
                var member = method.Module.ResolveMember(BitConverter.ToInt32(bytes, offset),
                    method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null);
                if (member is Type type) yield return type;
                else if (member?.DeclaringType is { } declaring) yield return declaring;
            }
            offset += operand switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, offset),
                _ => 4
            };
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "LaserDrawing.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Cannot locate LaserDrawing.sln for architecture checks.");
    }
}
