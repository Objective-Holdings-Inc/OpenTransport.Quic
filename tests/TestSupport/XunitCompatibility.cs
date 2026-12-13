// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// The upstream suite is written for xunit v2 and Microsoft.DotNet.XUnitExtensions (an Arcade package that is not on
// nuget.org). This file re-creates the few shapes it uses on xunit v3, so the upstream test files stay unchanged.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit.Sdk;
using Xunit.v3;

// The upstream files say `using Xunit.Abstractions;`; ITestOutputHelper lives in Xunit in xunit v3.
namespace Xunit.Abstractions { }

// The upstream files say `using TestUtilities;` for the TestEventListener and test orderers this suite does not use.
namespace TestUtilities { }

namespace Microsoft.DotNet.XUnitExtensions
{
    /// <summary>Thrown by a test to report that it cannot run in this environment; the test is reported as skipped.</summary>
    public sealed class SkipTestException : Exception
    {
        public SkipTestException() { }

        public SkipTestException(string reason)
            : base(reason) { }

        public SkipTestException(string reason, Exception innerException)
            : base(reason, innerException) { }
    }
}

namespace Xunit
{
    /// <summary>The operating systems a test is written for, with the Arcade values.</summary>
    [Flags]
    public enum TestPlatforms
    {
        Windows = 1,
        Linux = 2,
        OSX = 4,
        FreeBSD = 8,
        NetBSD = 16,
        illumos = 32,
        Solaris = 64,
        iOS = 128,
        tvOS = 256,
        Android = 512,
        Browser = 1024,
        MacCatalyst = 2048,
        LinuxBionic = 4096,
        Wasi = 8192,
        AnyUnix = Any & ~Windows,
        Any =
            Windows
            | Linux
            | OSX
            | FreeBSD
            | NetBSD
            | illumos
            | Solaris
            | iOS
            | tvOS
            | Android
            | Browser
            | MacCatalyst
            | LinuxBionic
            | Wasi,
    }

    internal static class TestPlatformsExtensions
    {
        internal static bool IsCurrent(this TestPlatforms platforms) =>
            (platforms.HasFlag(TestPlatforms.Windows) && OperatingSystem.IsWindows())
            || (platforms.HasFlag(TestPlatforms.Linux) && OperatingSystem.IsLinux())
            || (platforms.HasFlag(TestPlatforms.OSX) && OperatingSystem.IsMacOS())
            || (platforms.HasFlag(TestPlatforms.FreeBSD) && OperatingSystem.IsFreeBSD())
            || (platforms.HasFlag(TestPlatforms.iOS) && OperatingSystem.IsIOS())
            || (platforms.HasFlag(TestPlatforms.tvOS) && OperatingSystem.IsTvOS())
            || (platforms.HasFlag(TestPlatforms.Android) && OperatingSystem.IsAndroid())
            || (platforms.HasFlag(TestPlatforms.Browser) && OperatingSystem.IsBrowser())
            || (platforms.HasFlag(TestPlatforms.MacCatalyst) && OperatingSystem.IsMacCatalyst())
            || (platforms.HasFlag(TestPlatforms.Wasi) && OperatingSystem.IsWasi());
    }

    /// <summary>Evaluates the static bool members a conditional attribute names.</summary>
    internal static class TestCondition
    {
        /// <summary>The reason to skip, or <see langword="null"/> when every named member is true.</summary>
        internal static string? GetSkipReason(Type conditionType, string[] memberNames)
        {
            foreach (string name in memberNames)
            {
                if (!Evaluate(conditionType, name))
                {
                    return $"Condition {conditionType.Name}.{name} is false";
                }
            }
            return null;
        }

        internal static bool Evaluate(Type conditionType, string memberName)
        {
            const BindingFlags Flags =
                BindingFlags.Public
                | BindingFlags.NonPublic
                | BindingFlags.Static
                | BindingFlags.FlattenHierarchy;
            PropertyInfo? property = conditionType.GetProperty(memberName, Flags);
            if (property is not null)
            {
                return (bool)property.GetValue(null)!;
            }
            MethodInfo? method = conditionType.GetMethod(memberName, Flags, Type.EmptyTypes);
            if (method is not null)
            {
                return (bool)method.Invoke(null, null)!;
            }
            FieldInfo field =
                conditionType.GetField(memberName, Flags)
                ?? throw new InvalidOperationException(
                    $"{conditionType.Name} has no static bool member {memberName}."
                );
            return (bool)field.GetValue(null)!;
        }
    }

    /// <summary>A fact that runs only when every named static bool member of <c>conditionType</c> is true.</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class ConditionalFactAttribute : FactAttribute
    {
        public ConditionalFactAttribute(Type conditionType, params string[] conditionMemberNames)
            : this(null, -1, conditionType, conditionMemberNames) { }

        public ConditionalFactAttribute(
            [CallerFilePath] string? sourceFilePath = null,
            [CallerLineNumber] int sourceLineNumber = -1
        )
            : this(sourceFilePath, sourceLineNumber, null, []) { }

        private ConditionalFactAttribute(
            string? sourceFilePath,
            int sourceLineNumber,
            Type? conditionType,
            string[] conditionMemberNames
        )
            : base(sourceFilePath, sourceLineNumber)
        {
            SkipExceptions = [typeof(Microsoft.DotNet.XUnitExtensions.SkipTestException)];
            ConditionType = conditionType;
            ConditionMemberNames = conditionMemberNames;
            if (conditionType is not null)
            {
                Skip = TestCondition.GetSkipReason(conditionType, conditionMemberNames);
            }
        }

        public Type? ConditionType { get; }

        public string[] ConditionMemberNames { get; }
    }

    /// <summary>A theory that runs only when every named static bool member of <c>conditionType</c> is true.</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class ConditionalTheoryAttribute : TheoryAttribute
    {
        public ConditionalTheoryAttribute(Type conditionType, params string[] conditionMemberNames)
            : this(null, -1, conditionType, conditionMemberNames) { }

        public ConditionalTheoryAttribute(
            [CallerFilePath] string? sourceFilePath = null,
            [CallerLineNumber] int sourceLineNumber = -1
        )
            : this(sourceFilePath, sourceLineNumber, null, []) { }

        private ConditionalTheoryAttribute(
            string? sourceFilePath,
            int sourceLineNumber,
            Type? conditionType,
            string[] conditionMemberNames
        )
            : base(sourceFilePath, sourceLineNumber)
        {
            SkipExceptions = [typeof(Microsoft.DotNet.XUnitExtensions.SkipTestException)];
            ConditionType = conditionType;
            ConditionMemberNames = conditionMemberNames;
            if (conditionType is not null)
            {
                Skip = TestCondition.GetSkipReason(conditionType, conditionMemberNames);
            }
        }

        public Type? ConditionType { get; }

        public string[] ConditionMemberNames { get; }
    }

    /// <summary>
    /// Skips every test of the class unless the named static bool members are true. xunit v3 has no class-level
    /// skip, so the check runs before each test and reports a dynamic skip.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ConditionalClassAttribute : BeforeAfterTestAttribute
    {
        private readonly Type _conditionType;
        private readonly string[] _conditionMemberNames;

        public ConditionalClassAttribute(Type conditionType, params string[] conditionMemberNames)
        {
            _conditionType = conditionType;
            _conditionMemberNames = conditionMemberNames;
        }

        public Type ConditionType => _conditionType;

        public string[] ConditionMemberNames => _conditionMemberNames;

        public override void Before(MethodInfo methodUnderTest, IXunitTest test)
        {
            string? reason = TestCondition.GetSkipReason(_conditionType, _conditionMemberNames);
            if (reason is not null)
            {
                Assert.Skip(reason);
            }
        }
    }

    /// <summary>The test runs only on the listed platforms.</summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
    public sealed class PlatformSpecificAttribute : BeforeAfterTestAttribute
    {
        private readonly TestPlatforms _platforms;

        public PlatformSpecificAttribute(TestPlatforms platforms) => _platforms = platforms;

        public TestPlatforms Platforms => _platforms;

        public override void Before(MethodInfo methodUnderTest, IXunitTest test) =>
            Assert.SkipUnless(_platforms.IsCurrent(), $"Test is specific to {_platforms}");
    }

    /// <summary>The test does not run on the listed platforms.</summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
    public sealed class SkipOnPlatformAttribute : BeforeAfterTestAttribute
    {
        private readonly TestPlatforms _platforms;
        private readonly string _reason;

        public SkipOnPlatformAttribute(TestPlatforms platforms, string reason)
        {
            _platforms = platforms;
            _reason = reason;
        }

        public TestPlatforms Platforms => _platforms;

        public string Reason => _reason;

        public override void Before(MethodInfo methodUnderTest, IXunitTest test) =>
            Assert.SkipWhen(_platforms.IsCurrent(), _reason);
    }

    /// <summary>The test is skipped while the linked issue is open, on the listed platforms or while a condition holds.</summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
    public sealed class ActiveIssueAttribute : BeforeAfterTestAttribute
    {
        private readonly string _issue;
        private readonly TestPlatforms _platforms;
        private readonly Type? _conditionType;
        private readonly string[] _conditionMemberNames;

        public ActiveIssueAttribute(string issue, TestPlatforms platforms = TestPlatforms.Any)
        {
            _issue = issue;
            _platforms = platforms;
            _conditionMemberNames = [];
        }

        public ActiveIssueAttribute(
            string issue,
            Type conditionType,
            params string[] conditionMemberNames
        )
        {
            _issue = issue;
            _platforms = TestPlatforms.Any;
            _conditionType = conditionType;
            _conditionMemberNames = conditionMemberNames;
        }

        public string Issue => _issue;

        public TestPlatforms Platforms => _platforms;

        public Type? ConditionType => _conditionType;

        public string[] ConditionMemberNames => _conditionMemberNames;

        public override void Before(MethodInfo methodUnderTest, IXunitTest test)
        {
            bool skip = _conditionType is null
                ? _platforms.IsCurrent()
                : _conditionMemberNames.All(name => TestCondition.Evaluate(_conditionType, name));
            Assert.SkipWhen(skip, $"Active issue {_issue}");
        }
    }

    /// <summary>Marks a test that runs long. Arcade excludes these from the inner loop; this suite runs them.</summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
    public sealed class OuterLoopAttribute : Attribute, ITraitAttribute
    {
        public OuterLoopAttribute(
            string? reason = null,
            TestPlatforms platforms = TestPlatforms.Any
        )
        {
            Reason = reason;
            Platforms = platforms;
        }

        public string? Reason { get; }

        public TestPlatforms Platforms { get; }

        public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
            [new KeyValuePair<string, string>("category", "OuterLoop")];
    }
}
