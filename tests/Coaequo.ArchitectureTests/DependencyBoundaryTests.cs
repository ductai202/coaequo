using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Platform.Application;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Infrastructure;
using Coaequo.Modules.Reconciliation.Application;
using Xunit;

namespace Coaequo.ArchitectureTests;

/// <summary>Regression guard, not a sandbox for hostile in-process code.</summary>
public sealed class DependencyBoundaryTests
{
    private static readonly Assembly Modules = typeof(ITargetOutcomeReader).Assembly;
    private static readonly IReadOnlyDictionary<ushort, OpCode> Opcodes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .GroupBy(opcode => unchecked((ushort)opcode.Value))
        .ToDictionary(group => group.Key, group => group.First());

    [Fact]
    public void GuardRejectsRealDirectAndTransitiveBadDependencyFixtures()
    {
        // These fixtures refer to the actual internal writer through InternalsVisibleTo.
        var direct = FindPath(typeof(DirectBad), IsTargetMutationCapability, t => t.Assembly == typeof(DirectBad).Assembly);
        Assert.NotNull(direct);
        Assert.Equal(typeof(ITargetWriteAdapter), direct[^1]);

        var indirect = FindPath(typeof(TransitiveBad), IsTargetMutationCapability, t => t.Assembly == typeof(TransitiveBad).Assembly);
        Assert.NotNull(indirect);
        Assert.Contains(typeof(SharedEscape), indirect);
        Assert.Equal(typeof(ITargetWriteAdapter), indirect[^1]);

        var methodBody = FindPath(typeof(BodyOnlyBad), IsTargetMutationCapability, t => t.Assembly == typeof(BodyOnlyBad).Assembly);
        Assert.NotNull(methodBody);
        Assert.Contains(typeof(SharedEscape), methodBody);
        Assert.Equal(typeof(ITargetWriteAdapter), methodBody[^1]);

        Assert.Null(FindPath(typeof(ReadOnlyGood), IsTargetMutationCapability, t => t.Assembly == typeof(ReadOnlyGood).Assembly));
    }

    [Fact]
    public void ActualPlatformAndExecutionDependencyClosuresRespectCapabilityBoundaries()
    {
        var platform = Modules.GetTypes().Where(t => InModule(t, "Platform")).ToArray();
        var execution = Modules.GetTypes().Where(t => InModule(t, "Execution")).ToArray();
        Assert.Contains(typeof(PlatformService), platform);
        Assert.Contains(typeof(ITargetWriteAdapter), execution);
        Assert.Contains(typeof(SimulatorTargetAdapter), execution);
        Assert.Contains(typeof(ITargetOutcomeReader), execution);

        foreach (var root in platform)
        {
            var path = FindPath(root, t => IsTargetMutationCapability(t) || IsServiceLocator(t),
                t => t.Assembly == Modules);
            Assert.True(path is null, PathMessage(path));
        }

        // Intelligence must never be an execution dependency, even when a new module is added.
        foreach (var root in execution)
        {
            var path = FindPath(root, t => InModule(t, "Intelligence"), t => t.Assembly == Modules);
            Assert.True(path is null, PathMessage(path));
        }

        // At S01 no Intelligence module is composed. If it appears later, the rule is real,
        // but S03 must also test actual AI tool and service registrations (not just these types).
        foreach (var root in Modules.GetTypes().Where(t => InModule(t, "Intelligence")))
        {
            var path = FindPath(root, t => IsTargetMutationCapability(t) || IsServiceLocator(t),
                t => t.Assembly == Modules && t != typeof(ITargetOutcomeReader));
            Assert.True(path is null, PathMessage(path));
        }
    }

    [Fact]
    public void ActualRegisteredOutcomeReaderCannotBeWriterAndOnlyWorkerRegistersWriter()
    {
        foreach (var allowWorkerWrites in new[] { false, true })
        {
            var services = new ServiceCollection();
            services.AddLogging();
            var config = new ConfigurationBuilder().Build();
            services.AddSingleton<IConfiguration>(config);
            services.AddSingleton<Store>();
            services.AddSourcesMapping(config);
            if (!allowWorkerWrites)
            {
                services.AddSingleton<PlatformService>();
                services.AddScoped<ReconciliationService>();
            }
            // The real composition method, not a test-created imitation of the service graph.
            services.AddExecution(allowWorkerWrites);
            Assert.Single(services, s => s.ServiceType == typeof(ITargetOutcomeReader));
            Assert.DoesNotContain(services, s => InModule(s.ServiceType, "Intelligence"));
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true
            });
            var reader = provider.GetRequiredService<ITargetOutcomeReader>();
            Assert.IsType<SimulatorOutcomeReader>(reader);
            Assert.False(reader is ITargetWriteAdapter);
            Assert.DoesNotContain(reader.GetType().GetInterfaces(), IsTargetMutationCapability);
            Assert.All(typeof(ITargetOutcomeReader).GetMethods(), method =>
                Assert.Contains(method.Name, new[] { "GetCapabilityAsync", "LookupAsync" }));

            var writers = services.Where(s => s.ServiceType == typeof(ITargetWriteAdapter)).ToArray();
            if (allowWorkerWrites)
            {
                Assert.Single(writers);
                Assert.IsType<SimulatorTargetAdapter>(provider.GetRequiredService<ITargetWriteAdapter>());
                Assert.NotSame(reader, provider.GetRequiredService<ITargetWriteAdapter>());
            }
            else
            {
                Assert.Empty(writers);
                Assert.Null(provider.GetService<ITargetWriteAdapter>());
                Assert.Null(provider.GetService<SimulatorTargetAdapter>());
                Assert.Null(provider.GetService<ExecutionDispatcher>());
            }
        }
    }

    private static bool InModule(Type type, string module)
    {
        var prefix = "Coaequo.Modules." + module;
        return type.Namespace == prefix || type.Namespace?.StartsWith(prefix + ".", StringComparison.Ordinal) == true;
    }

    private static bool IsServiceLocator(Type type) => type == typeof(IServiceProvider)
        || type == typeof(IServiceScopeFactory);
    private static bool IsTargetMutationCapability(Type type) => type == typeof(ITargetWriteAdapter)
        || typeof(ITargetWriteAdapter).IsAssignableFrom(type)
        || type == typeof(SimulatorTransport) || type == typeof(DispatchCommand);
    private static string PathMessage(IReadOnlyList<Type>? path) =>
        path is null ? "" : "Forbidden capability path: " + string.Join(" -> ", path.Select(t => t.FullName));

    // BFS traverses the SAME graph for the known-bad fixture and actual module types.
    // Reflection/namespace checks do not constitute process or memory isolation.
    private static IReadOnlyList<Type>? FindPath(Type start, Predicate<Type> forbidden, Predicate<Type> recurse)
    {
        var queue = new Queue<Type>();
        var previous = new Dictionary<Type, Type?> { [start] = null };
        queue.Enqueue(start);
        while (queue.TryDequeue(out var current))
        {
            foreach (var dependency in Dependencies(current).Distinct())
            {
                if (previous.ContainsKey(dependency)) continue;
                previous[dependency] = current;
                if (forbidden(dependency))
                {
                    var path = new List<Type> { dependency };
                    for (Type? p = current; p is not null; p = previous[p]) path.Add(p);
                    path.Reverse();
                    return path;
                }
                if (recurse(dependency)) queue.Enqueue(dependency);
            }
        }
        return null;
    }

    private static IEnumerable<Type> Expand(Type? type)
    {
        if (type is null || type.IsGenericParameter) yield break;
        if (type.HasElementType)
        {
            foreach (var item in Expand(type.GetElementType())) yield return item;
            yield break;
        }
        if (type.IsGenericType)
        {
            yield return type.GetGenericTypeDefinition();
            foreach (var argument in type.GetGenericArguments())
                foreach (var item in Expand(argument)) yield return item;
        }
        else yield return type;
    }

    private static IEnumerable<Type> Dependencies(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var candidate in new[] { type.BaseType }.Concat(type.GetInterfaces()).Concat(type.GetNestedTypes(flags)))
            foreach (var dependency in Expand(candidate)) yield return dependency;
        foreach (var field in type.GetFields(flags))
            foreach (var item in Expand(field.FieldType)) yield return item;
        foreach (var property in type.GetProperties(flags))
            foreach (var item in Expand(property.PropertyType)) yield return item;
        foreach (var member in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
        {
            foreach (var item in MemberTypes(member)) yield return item;
            foreach (var reference in BodyReferences(member))
                foreach (var item in MemberTypes(reference)) yield return item;
        }
    }

    private static IEnumerable<Type> MemberTypes(MemberInfo member)
    {
        foreach (var t in Expand(member is Type direct ? direct : member.DeclaringType)) yield return t;
        if (member is MethodBase method)
        {
            foreach (var parameter in method.GetParameters())
                foreach (var t in Expand(parameter.ParameterType)) yield return t;
            if (method is MethodInfo info)
            {
                foreach (var t in Expand(info.ReturnType)) yield return t;
                foreach (var argument in info.GetGenericArguments())
                    foreach (var t in Expand(argument)) yield return t;
            }
        }
        if (member is FieldInfo field)
            foreach (var t in Expand(field.FieldType)) yield return t;
    }

    private static IEnumerable<MemberInfo> BodyReferences(MethodBase member)
    {
        var body = member.GetMethodBody();
        if (body is null) yield break;
        foreach (var local in body.LocalVariables) yield return local.LocalType;
        foreach (var clause in body.ExceptionHandlingClauses)
            if (clause.Flags == ExceptionHandlingClauseOptions.Clause && clause.CatchType is { } caught) yield return caught;
        var il = body.GetILAsByteArray();
        if (il is null) yield break;
        for (var offset = 0; offset < il.Length;)
        {
            ushort key = il[offset++];
            if (key == 0xfe) key = (ushort)(0xfe00 | il[offset++]);
            var opcode = Opcodes[key];
            var argumentSize = opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => checked(4 + 4 * BitConverter.ToInt32(il, offset)),
                _ => 4
            };
            if (opcode.OperandType is OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType)
            {
                var token = BitConverter.ToInt32(il, offset);
                var resolved = member.Module.ResolveMember(token,
                    member.DeclaringType?.GetGenericArguments(),
                    member.IsGenericMethod ? member.GetGenericArguments() : null);
                if (resolved is null) throw new InvalidOperationException("Unresolved IL member dependency.");
                yield return resolved;
            }
            offset = checked(offset + argumentSize);
        }
    }

    private sealed class DirectBad(ITargetWriteAdapter writer)
    {
        public object Leak() => writer;
    }

    private sealed class SharedEscape(ITargetWriteAdapter writer)
    {
        public object Leak() => writer;
    }

    private sealed class TransitiveBad(SharedEscape helper)
    {
        public object Leak() => helper.Leak();
    }

    private sealed class BodyOnlyBad
    {
        // No writer field/signature. A direct helper method reference occurs only in IL.
        public static object? Leak() => typeof(SharedEscape).GetMethod("Leak");
    }

    private sealed class ReadOnlyGood(ITargetOutcomeReader reader)
    {
        public object ReadCapability() => reader;
    }
}
