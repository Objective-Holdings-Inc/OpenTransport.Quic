// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>Design lock D2 (own msquic binding, no reflection into the framework) and D6 (no engine in the surface).</summary>
public sealed partial class ArchitectureTests
{
    // Reflection and runtime-internals access that product code must not use. Native calls go through
    // NativeLibrary, function pointers and [UnmanagedCallersOnly]; nothing is looked up by name at run time.
    private static readonly string[] s_forbiddenInProductCode =
    [
        "UnsafeAccessor",
        "using System.Reflection",
        "System.Reflection.",
        "BindingFlags",
        "MethodInfo",
        "FieldInfo",
        "PropertyInfo",
        "GetMethod(",
        "GetField(",
        "GetProperty(",
        "Assembly.Load",
        "Type.GetType(",
        "Activator.CreateInstance",
        "DynamicInvoke",
        "GetDelegateForFunctionPointer",
        "DllImport(",
    ];

    [Test]
    public async Task NoReflectionIntoSystemNetQuic()
    {
        // The managed layer does not depend on the framework library at all.
        string[] references =
        [
            .. typeof(QuicConnection).Assembly.GetReferencedAssemblies().Select(name => name.Name!),
        ];
        await Assert.That(references).DoesNotContain("System.Net.Quic");

        List<string> offences = [];
        foreach (string file in Repository.Files("src", ".cs"))
        {
            string[] lines = await File.ReadAllLinesAsync(file);
            for (int number = 0; number < lines.Length; number++)
            {
                string code = StripComment(lines[number]);
                foreach (string forbidden in s_forbiddenInProductCode)
                {
                    if (code.Contains(forbidden, StringComparison.Ordinal))
                    {
                        offences.Add(
                            $"{Path.GetRelativePath(Repository.Root, file)}:{number + 1}: {forbidden}"
                        );
                    }
                }

                if (FrameworkQuicType().IsMatch(code))
                {
                    offences.Add(
                        $"{Path.GetRelativePath(Repository.Root, file)}:{number + 1}: System.Net.Quic"
                    );
                }
            }
        }

        await Assert.That(offences).IsEmpty();
    }

    [Test]
    public async Task PublicSurfaceNamesNoEngine()
    {
        Assembly assembly = typeof(QuicConnection).Assembly;
        List<string> offences = [];

        foreach (Type type in assembly.GetExportedTypes())
        {
            if (type.Namespace != "OpenTransport.Quic")
            {
                offences.Add($"{type.FullName}: public type outside OpenTransport.Quic");
            }

            CheckName(type.FullName!, type.FullName!, offences);

            foreach (
                MemberInfo member in type.GetMembers(
                    BindingFlags.Public
                        | BindingFlags.NonPublic
                        | BindingFlags.Instance
                        | BindingFlags.Static
                        | BindingFlags.DeclaredOnly
                )
            )
            {
                if (!IsPublicOrProtected(member))
                {
                    continue;
                }

                CheckName(member.Name, $"{type.FullName}.{member.Name}", offences);
                foreach (Type used in SignatureTypes(member))
                {
                    if (!IsNeutral(used))
                    {
                        offences.Add(
                            $"{type.FullName}.{member.Name}: signature uses {used.FullName}"
                        );
                    }
                }
            }
        }

        await Assert.That(offences).IsEmpty();
    }

    private static void CheckName(string name, string where, List<string> offences)
    {
        foreach (
            string engine in new[] { "msquic", "quictls", "openssl", "quiche", "ngtcp2", "quinn" }
        )
        {
            if (name.Contains(engine, StringComparison.OrdinalIgnoreCase))
            {
                offences.Add($"{where}: names the engine {engine}");
            }
        }
    }

    private static bool IsPublicOrProtected(MemberInfo member) =>
        member switch
        {
            MethodBase method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly,
            FieldInfo field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly,
            PropertyInfo property => (property.GetMethod is { } get && IsPublicOrProtected(get))
                || (property.SetMethod is { } set && IsPublicOrProtected(set)),
            EventInfo @event => @event.AddMethod is { } add && IsPublicOrProtected(add),
            _ => false,
        };

    private static IEnumerable<Type> SignatureTypes(MemberInfo member)
    {
        IEnumerable<Type> types = member switch
        {
            MethodInfo method => method
                .GetParameters()
                .Select(p => p.ParameterType)
                .Append(method.ReturnType),
            ConstructorInfo constructor => constructor.GetParameters().Select(p => p.ParameterType),
            PropertyInfo property => property
                .GetIndexParameters()
                .Select(p => p.ParameterType)
                .Append(property.PropertyType),
            FieldInfo field => [field.FieldType],
            EventInfo @event => [@event.EventHandlerType!],
            _ => [],
        };

        return types.SelectMany(Flatten);
    }

    private static IEnumerable<Type> Flatten(Type type)
    {
        if (type.HasElementType)
        {
            return Flatten(type.GetElementType()!);
        }

        return type.IsGenericType
            ? type.GetGenericArguments().SelectMany(Flatten).Append(type.GetGenericTypeDefinition())
            : [type];
    }

    // The surface uses framework types and its own; any other namespace would leak the engine's binding.
    private static bool IsNeutral(Type type) =>
        type.IsGenericParameter
        || type.Namespace is null
        || type.Namespace == "System"
        || type.Namespace.StartsWith("System.", StringComparison.Ordinal)
        || type.Namespace == "OpenTransport.Quic";

    // A type or namespace of the framework library: System.Net.Quic.QuicConnection, using System.Net.Quic, and so on.
    [GeneratedRegex(@"System\.Net\.Quic(\.[A-Za-z]|;)")]
    private static partial Regex FrameworkQuicType();

    private static string StripComment(string line)
    {
        int comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment < 0 ? line : line[..comment];
    }
}
