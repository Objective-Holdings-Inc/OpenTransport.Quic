// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Design lock D1: the public surface of OpenTransport.Quic is the public surface of System.Net.Quic. Both are read as
/// metadata (types, members, signatures, parameter names and defaults, constants, attributes) so nothing is loaded for
/// execution, and the reference assembly is the one from the installed targeting pack of the running runtime.
/// </summary>
public sealed class SurfaceParityTests
{
    private const string REFERENCE_NAMESPACE = "System.Net.Quic";
    private const string OUR_NAMESPACE = "OpenTransport.Quic";

    // Attributes the compiler adds or that do not change what callers can write.
    private static readonly HashSet<string> s_ignoredAttributes =
    [
        "System.Runtime.CompilerServices.NullableAttribute",
        "System.Runtime.CompilerServices.NullableContextAttribute",
        "System.Runtime.CompilerServices.CompilerGeneratedAttribute",
        "System.Runtime.CompilerServices.AsyncStateMachineAttribute",
        // How an async method builds its task (the pooled builder of ReceiveDatagramAsync, issue OpenTransport.Quic-archive#13): not callable surface
        "System.Runtime.CompilerServices.AsyncMethodBuilderAttribute",
        "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute",
        "System.Runtime.CompilerServices.IteratorStateMachineAttribute",
        "System.Runtime.CompilerServices.IsReadOnlyAttribute",
        "System.Runtime.CompilerServices.IsByRefLikeAttribute",
        "System.Runtime.CompilerServices.RequiredMemberAttribute",
        "System.Runtime.CompilerServices.ExtensionAttribute",
        "System.Diagnostics.DebuggerStepThroughAttribute",
        "System.Diagnostics.DebuggerHiddenAttribute",
        "System.Diagnostics.DebuggerBrowsableAttribute",
        "System.Diagnostics.DebuggerDisplayAttribute",
        "System.Reflection.DefaultMemberAttribute",
        "System.Runtime.InteropServices.StructLayoutAttribute",
        "System.Runtime.Versioning.NonVersionableAttribute",
    ];

    // Surface allow-list beyond System.Net.Quic (design lock D4 datagrams, plus OT-SES-945 send buffering):
    // every surface line System.Net.Quic does not have. Adding a public member means adding its line here and in
    // PublicAPI.Unshipped.txt.
    private static readonly string[] s_surfaceAdditions =
    [
        "OpenTransport.Quic.QuicConnectionOptions: property System.Boolean DatagramReceiveEnabled { public get; public set; }",
        "OpenTransport.Quic.QuicConnectionOptions: property System.Int32 DatagramMaxReceiveLength { public get; public set; }",
        "OpenTransport.Quic.QuicConnectionOptions: property System.Nullable<System.Boolean> SendBufferingEnabled { public get; public set; }",
        "OpenTransport.Quic.QuicConnection: property System.Boolean DatagramSendEnabled { public get; }",
        "OpenTransport.Quic.QuicConnection: property System.Int32 DatagramMaxSendLength { public get; }",
        "OpenTransport.Quic.QuicConnection: method System.Void SendDatagram(System.ReadOnlySpan<System.Byte> datagram, OpenTransport.Quic.QuicDatagramSendOptions options = 0) public",
        "OpenTransport.Quic.QuicConnection: method System.Threading.Tasks.ValueTask<System.Int32> ReceiveDatagramAsync(System.Memory<System.Byte> buffer, System.Threading.CancellationToken cancellationToken = null) public",
        "OpenTransport.Quic.QuicListener: property static System.Boolean SendBufferingEnabled { public get; public set; }",
        "enum [Flags] System.Int32 OpenTransport.Quic.QuicDatagramSendOptions [System.FlagsAttribute()]",
        "OpenTransport.Quic.QuicDatagramSendOptions : System.Enum",
        "OpenTransport.Quic.QuicDatagramSendOptions implements System.IComparable",
        "OpenTransport.Quic.QuicDatagramSendOptions implements System.IConvertible",
        "OpenTransport.Quic.QuicDatagramSendOptions implements System.IFormattable",
        "OpenTransport.Quic.QuicDatagramSendOptions implements System.ISpanFormattable",
        "OpenTransport.Quic.QuicDatagramSendOptions: field System.Int32 value__ public",
        "OpenTransport.Quic.QuicDatagramSendOptions: field static const OpenTransport.Quic.QuicDatagramSendOptions None = 0 public",
        "OpenTransport.Quic.QuicDatagramSendOptions: field static const OpenTransport.Quic.QuicDatagramSendOptions Priority = 1 public",
        "OpenTransport.Quic.QuicDatagramSendOptions: field static const OpenTransport.Quic.QuicDatagramSendOptions DropIfBlocked = 2 public",
    ];

    private const BindingFlags DECLARED =
        BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.Instance
        | BindingFlags.Static
        | BindingFlags.DeclaredOnly;

    [Test]
    public async Task PublicSurfaceMatchesSystemNetQuicExceptDatagrams()
    {
        string referenceDirectory = ReferencePackDirectory();
        string referenceAssemblyPath = Path.Combine(referenceDirectory, "System.Net.Quic.dll");
        string ourAssemblyPath = typeof(QuicConnection).Assembly.Location;

        // Every reference assembly resolves the signatures; our assembly is read next to them.
        string[] paths = [.. Directory.GetFiles(referenceDirectory, "*.dll"), ourAssemblyPath];
        using MetadataLoadContext context = new(
            new PathAssemblyResolver(paths),
            coreAssemblyName: "System.Runtime"
        );

        string[] expected =
        [
            .. Describe(context.LoadFromAssemblyPath(referenceAssemblyPath))
                .Select(line =>
                    line.Replace(REFERENCE_NAMESPACE, OUR_NAMESPACE, StringComparison.Ordinal)
                )
                .Order(StringComparer.Ordinal),
        ];
        string[] actual =
        [
            .. Describe(context.LoadFromAssemblyPath(ourAssemblyPath))
                .Order(StringComparer.Ordinal),
        ];

        Console.WriteLine($"reference {referenceAssemblyPath}: {expected.Length} surface lines");
        await Assert.That(expected.Length).IsGreaterThan(100);

        // The only lines we have that System.Net.Quic does not are the datagram members and the send buffering options, exactly.
        await Assert
            .That(actual.Except(expected, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            .IsEquivalentTo(s_surfaceAdditions.Order(StringComparer.Ordinal));
        await Assert.That(expected.Except(actual, StringComparer.Ordinal).ToArray()).IsEmpty();
    }

    /// <summary>The targeting pack that matches the running shared framework, e.g. packs/Microsoft.NETCore.App.Ref/11.0.0/ref/net11.0.</summary>
    private static string ReferencePackDirectory()
    {
        // .../dotnet/shared/Microsoft.NETCore.App/11.0.0/
        string runtimeDirectory = RuntimeEnvironment
            .GetRuntimeDirectory()
            .TrimEnd(Path.DirectorySeparatorChar);
        string version = Path.GetFileName(runtimeDirectory);
        string dotnetRoot = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."));
        string packs = Path.Combine(
            dotnetRoot,
            "packs",
            "Microsoft.NETCore.App.Ref",
            version,
            "ref"
        );
        string moniker = $"net{Environment.Version.Major}.{Environment.Version.Minor}";
        string directory = Path.Combine(packs, moniker);
        if (!File.Exists(Path.Combine(directory, "System.Net.Quic.dll")))
        {
            throw new FileNotFoundException(
                $"The reference assembly System.Net.Quic.dll of the {version} targeting pack was not found in {directory}."
            );
        }

        return directory;
    }

    private static IEnumerable<string> Describe(Assembly assembly)
    {
        foreach (Type type in assembly.GetExportedTypes())
        {
            string name = type.FullName!;
            yield return $"{Kind(type)} {name}{Attributes(type.CustomAttributes)}";
            yield return $"{name} : {(type.BaseType is null ? "-" : TypeName(type.BaseType))}";
            foreach (Type implemented in type.GetInterfaces())
            {
                yield return $"{name} implements {TypeName(implemented)}";
            }

            foreach (MemberInfo member in type.GetMembers(DECLARED))
            {
                string? line = member switch
                {
                    ConstructorInfo constructor when IsVisible(constructor) =>
                        $".ctor{Parameters(constructor.GetParameters())}{Visibility(constructor)}",
                    MethodInfo method when IsVisible(method) && !method.IsSpecialName =>
                        $"method {(method.IsStatic ? "static " : "")}{MethodKind(method)}{TypeName(method.ReturnType)} {method.Name}{Generics(method)}{Parameters(method.GetParameters())}{Visibility(method)}{Attributes(method.CustomAttributes)}{Attributes(method.ReturnParameter.CustomAttributes, "return ")}",
                    PropertyInfo property when IsVisible(property) => DescribeProperty(property),
                    FieldInfo field when IsVisible(field) =>
                        $"field {(field.IsStatic ? "static " : "")}{(field.IsLiteral ? "const " : "")}{TypeName(field.FieldType)} {field.Name}{(field.IsLiteral ? " = " + Value(field.GetRawConstantValue()) : "")}{Visibility(field)}{Attributes(field.CustomAttributes)}",
                    EventInfo @event when IsVisible(@event) =>
                        $"event {TypeName(@event.EventHandlerType!)} {@event.Name}",
                    _ => null,
                };

                if (line is not null)
                {
                    yield return $"{name}: {line}";
                }
            }
        }
    }

    private static string DescribeProperty(PropertyInfo property)
    {
        string accessors = string.Join(
            " ",
            new[]
            {
                Accessor("get", property.GetMethod),
                Accessor("set", property.SetMethod),
            }.Where(text => text.Length > 0)
        );
        MethodInfo? anyAccessor = property.GetMethod ?? property.SetMethod;
        return $"property {(anyAccessor!.IsStatic ? "static " : "")}{MethodKind(anyAccessor)}{TypeName(property.PropertyType)} {property.Name}{IndexParameters(property)} {{ {accessors} }}{Attributes(property.CustomAttributes)}";

        static string Accessor(string name, MethodInfo? method)
        {
            if (method is null || !IsVisible(method))
            {
                return "";
            }

            bool init = method
                .ReturnParameter.GetRequiredCustomModifiers()
                .Any(modifier =>
                    modifier.FullName == "System.Runtime.CompilerServices.IsExternalInit"
                );
            return $"{Visibility(method).Trim()} {(init ? "init" : name)};".Trim();
        }
    }

    // Public and protected members form the surface; internal ones (the reference keeps internal constructors that
    // block the default one) are implementation details.
    private static bool IsVisible(MemberInfo member) =>
        member switch
        {
            MethodBase method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly,
            FieldInfo field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly,
            PropertyInfo property => (property.GetMethod is { } getter && IsVisible(getter))
                || (property.SetMethod is { } setter && IsVisible(setter)),
            EventInfo @event => @event.AddMethod is { } add && IsVisible(add),
            _ => false,
        };

    private static string Visibility(MemberInfo member) =>
        member switch
        {
            MethodBase { IsPublic: true } or FieldInfo { IsPublic: true } => " public",
            _ => " protected",
        };

    private static string Kind(Type type)
    {
        if (type.IsEnum)
        {
            string flags = type.CustomAttributes.Any(data =>
                data.AttributeType.FullName == "System.FlagsAttribute"
            )
                ? " [Flags]"
                : "";
            return $"enum{flags} {TypeName(type.GetEnumUnderlyingType())}";
        }

        if (type.IsValueType)
        {
            return $"struct{(type.IsSealed ? " sealed" : "")}";
        }

        if (type.IsInterface)
        {
            return "interface";
        }

        return $"class{(type.IsAbstract && type.IsSealed ? " static" : type.IsAbstract ? " abstract" : type.IsSealed ? " sealed" : "")}";
    }

    private static string MethodKind(MethodInfo method) =>
        method switch
        {
            { IsAbstract: true } => "abstract ",
            { IsVirtual: true, IsFinal: false, Attributes: var attributes }
                when (attributes & MethodAttributes.NewSlot) != 0 => "virtual ",
            { IsVirtual: true, IsFinal: false } => "override ",
            { IsVirtual: true, IsFinal: true } => "sealed override ",
            _ => "",
        };

    private static string Generics(MethodInfo method) =>
        method.IsGenericMethodDefinition
            ? $"<{string.Join(",", method.GetGenericArguments().Select(argument => argument.Name))}>"
            : "";

    private static string IndexParameters(PropertyInfo property) =>
        property.GetIndexParameters() is { Length: > 0 } indexParameters
            ? Parameters(indexParameters)
            : "";

    private static string Parameters(ParameterInfo[] parameters) =>
        $"({string.Join(", ", parameters.Select(Parameter))})";

    private static string Parameter(ParameterInfo parameter)
    {
        string modifier = parameter switch
        {
            { IsOut: true } => "out ",
            { ParameterType.IsByRef: true, IsIn: true } => "in ",
            { ParameterType.IsByRef: true } => "ref ",
            _ => "",
        };
        bool isParams = parameter.CustomAttributes.Any(data =>
            data.AttributeType.FullName == "System.ParamArrayAttribute"
        );
        string text =
            $"{(isParams ? "params " : "")}{modifier}{TypeName(parameter.ParameterType)} {parameter.Name}";
        if (parameter.HasDefaultValue)
        {
            text += $" = {Value(parameter.RawDefaultValue)}";
        }

        return text + Attributes(parameter.CustomAttributes);
    }

    private static string TypeName(Type type)
    {
        if (type.IsByRef)
        {
            return TypeName(type.GetElementType()!);
        }

        if (type.IsArray)
        {
            return $"{TypeName(type.GetElementType()!)}[]";
        }

        if (type.IsGenericType)
        {
            string definition = type.GetGenericTypeDefinition().FullName!;
            definition = definition[..definition.IndexOf('`', StringComparison.Ordinal)];
            return $"{definition}<{string.Join(",", type.GetGenericArguments().Select(TypeName))}>";
        }

        return type.IsGenericParameter ? type.Name : type.FullName!;
    }

    private static string Attributes(
        IEnumerable<CustomAttributeData> attributes,
        string prefix = ""
    ) =>
        string.Concat(
            attributes
                .Where(data => !s_ignoredAttributes.Contains(data.AttributeType.FullName!))
                .Select(data =>
                    $" [{prefix}{data.AttributeType.FullName}({string.Join(",", data.ConstructorArguments.Select(argument => Value(argument.Value)))}{string.Join("", data.NamedArguments.Select(argument => $",{argument.MemberName}={Value(argument.TypedValue.Value)}"))})]"
                )
                .Order(StringComparer.Ordinal)
        );

    private static string Value(object? value) =>
        value switch
        {
            null => "null",
            string text => $"\"{text}\"",
            Type type => $"typeof({TypeName(type)})",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "null",
        };
}
