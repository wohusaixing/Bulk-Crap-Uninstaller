/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Host;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostRegistryTests
{
    [TestMethod]
    public void ValueTypes_AreBackedUpDeletedAndRestoredWithTypeAndRawDataPreserved()
    {
        using var area = new RegistryTestArea();
        using (var key = area.CreateKey())
        {
            key.SetValue("sz", "hello registry", RegistryValueKind.String);
            key.SetValue("expand", @"%TEMP%\bcu-expand", RegistryValueKind.ExpandString);
            key.SetValue("dword", unchecked((int)0xDEADBEEF), RegistryValueKind.DWord);
            key.SetValue("qword", unchecked((long)0x1122334455667788), RegistryValueKind.QWord);
            key.SetValue("binary", new byte[] { 0, 1, 2, 128, 255 }, RegistryValueKind.Binary);
            key.SetValue("multi", new[] { "first", "second" }, RegistryValueKind.MultiString);
        }
        var engine = area.Engine;
        var names = new[] { "sz", "expand", "dword", "qword", "binary", "multi" };
        var originals = names.ToDictionary(n => n, n => engine.Capture(RegistryTargetKind.Value, area.ValueLocator(n)));
        var attempts = new List<(string Name, Guid Attempt)>();

        foreach (var name in names)
        {
            var attempt = Guid.NewGuid();
            var deleted = engine.Quarantine(originals[name], attempt);
            Assert.AreEqual(QuarantineOutcome.Quarantined, deleted.Outcome, name + ": " + deleted.Message);
            using (var key = area.OpenKey())
            {
                Assert.IsFalse(key.GetValueNames().Contains(name), "Value should be absent after quarantine: " + name);
            }
            attempts.Add((name, attempt));
        }

        foreach (var (name, attempt) in attempts)
        {
            var restored = engine.Restore(attempt);
            Assert.AreEqual(QuarantineOutcome.Restored, restored.Outcome, name + ": " + restored.Message);
            var after = engine.Capture(RegistryTargetKind.Value, area.ValueLocator(name));
            Assert.AreEqual(originals[name].Digest, after.Digest, "Raw type/data digest changed for " + name);
            Assert.AreEqual(originals[name].ValueSnapshot!.ValueType, after.ValueSnapshot!.ValueType);
            Assert.AreEqual(originals[name].ValueSnapshot.DataBase64, after.ValueSnapshot.DataBase64);
        }
        using (var key = area.OpenKey())
        {
            Assert.AreEqual("hello registry", key.GetValue("sz"));
            Assert.AreEqual(@"%TEMP%\bcu-expand", key.GetValue("expand", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            Assert.AreEqual(unchecked((int)0xDEADBEEF), key.GetValue("dword"));
            Assert.AreEqual(unchecked((long)0x1122334455667788), key.GetValue("qword"));
            CollectionAssert.AreEqual(new byte[] { 0, 1, 2, 128, 255 }, (byte[])key.GetValue("binary")!);
            CollectionAssert.AreEqual(new[] { "first", "second" }, (string[])key.GetValue("multi")!);
        }
    }

    [TestMethod]
    public void KeyTree_WithNestedSubkeysAndValues_RestoresIdentically()
    {
        using var area = new RegistryTestArea();
        using (var key = area.CreateKey())
        {
            key.SetValue("root-sz", "root", RegistryValueKind.String);
            key.SetValue("root-dword", 42, RegistryValueKind.DWord);
            using var child = key.CreateSubKey("Child", writable: true)!;
            child.SetValue("child-binary", new byte[] { 9, 8, 7 }, RegistryValueKind.Binary);
            using var deeper = child.CreateSubKey("Deeper", writable: true)!;
            deeper.SetValue("deep-qword", 123456789012345L, RegistryValueKind.QWord);
        }
        var engine = area.Engine;
        var original = engine.Capture(RegistryTargetKind.Key, area.KeyUnderTest);
        var attempt = Guid.NewGuid();

        var deleted = engine.Quarantine(original, attempt);

        Assert.AreEqual(QuarantineOutcome.Quarantined, deleted.Outcome, deleted.Message);
        Assert.IsNull(Registry.CurrentUser.OpenSubKey(area.RelativeKey));
        Assert.AreEqual("registry-quarantined", deleted.Record!.Status);

        var restored = engine.Restore(attempt);
        Assert.AreEqual(QuarantineOutcome.Restored, restored.Outcome, restored.Message);
        var after = engine.Capture(RegistryTargetKind.Key, area.KeyUnderTest);
        Assert.AreEqual(original.Digest, after.Digest);
        using var check = area.OpenKey();
        Assert.AreEqual("root", check.GetValue("root-sz"));
        using var checkChild = check.OpenSubKey("Child")!;
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, (byte[])checkChild.GetValue("child-binary")!);
        using var checkDeeper = checkChild.OpenSubKey("Deeper")!;
        Assert.AreEqual(123456789012345L, checkDeeper.GetValue("deep-qword"));
    }

    [TestMethod]
    public void Restore_RefusesToOverwriteValueRecreatedAtOriginalLocation()
    {
        using var area = new RegistryTestArea();
        using (var key = area.CreateKey()) key.SetValue("keep", "original", RegistryValueKind.String);
        var engine = area.Engine;
        var original = engine.Capture(RegistryTargetKind.Value, area.ValueLocator("keep"));
        var attempt = Guid.NewGuid();
        Assert.AreEqual(QuarantineOutcome.Quarantined, engine.Quarantine(original, attempt).Outcome);
        using (var key = area.OpenKey()) key.SetValue("keep", "new data", RegistryValueKind.String);

        var restored = engine.Restore(attempt);

        Assert.AreEqual(QuarantineOutcome.Stale, restored.Outcome, restored.Message);
        using var check = area.OpenKey();
        Assert.AreEqual("new data", check.GetValue("keep"));
    }

    [TestMethod]
    public void Quarantine_ChangedValueOrDeniedScope_DoesNotDelete()
    {
        using var area = new RegistryTestArea();
        using (var key = area.CreateKey()) key.SetValue("changing", "before", RegistryValueKind.String);
        var engine = area.Engine;
        var original = engine.Capture(RegistryTargetKind.Value, area.ValueLocator("changing"));
        using (var key = area.OpenKey()) key.SetValue("changing", "after", RegistryValueKind.String);

        var stale = engine.Quarantine(original, Guid.NewGuid());

        Assert.AreEqual(QuarantineOutcome.Stale, stale.Outcome, stale.Message);
        using var check = area.OpenKey();
        Assert.AreEqual("after", check.GetValue("changing"));
        var ex = Assert.ThrowsExactly<HostSecurityException>(() =>
            engine.Capture(RegistryTargetKind.Key, @"HKEY_CURRENT_USER\Software\SomeOtherKeyForTest"));
        Assert.AreEqual("OUTSIDE_TEST_REGISTRY_ROOT", ex.Code);
        Assert.ThrowsExactly<HostSecurityException>(() =>
            engine.Capture(RegistryTargetKind.Value, area.ValueLocator("bad") + "\n"));
    }

    [TestMethod]
    public void RawRegNoneAndBigEndianDword_RoundTripTypeAndBytesThroughQuarantineAndRestore()
    {
        using var area = new RegistryTestArea();
        using (var key = area.CreateKey())
        {
            Assert.AreEqual(0, RegSetValueExW(key.Handle, "none-value", 0, 0 /* REG_NONE */, new byte[] { 0xAA, 0xBB, 0x00 }, 3));
            Assert.AreEqual(0, RegSetValueExW(key.Handle, "big-endian-dword", 0, 5 /* REG_DWORD_BIG_ENDIAN */, new byte[] { 0x12, 0x34, 0x56, 0x78 }, 4));
        }
        var engine = area.Engine;
        var names = new[] { "none-value", "big-endian-dword" };

        foreach (var name in names)
        {
            var original = engine.Capture(RegistryTargetKind.Value, area.ValueLocator(name));
            var attempt = Guid.NewGuid();
            var deleted = engine.Quarantine(original, attempt);
            Assert.AreEqual(QuarantineOutcome.Quarantined, deleted.Outcome, name + ": " + deleted.Message);
            using (var key = area.OpenKey())
                Assert.IsFalse(key.GetValueNames().Contains(name), "Value should be deleted: " + name);

            var restored = engine.Restore(attempt);
            Assert.AreEqual(QuarantineOutcome.Restored, restored.Outcome, name + ": " + restored.Message);
            var after = engine.Capture(RegistryTargetKind.Value, area.ValueLocator(name));
            Assert.AreEqual(original.ValueSnapshot!.ValueType, after.ValueSnapshot!.ValueType, name);
            Assert.AreEqual(original.ValueSnapshot.DataBase64, after.ValueSnapshot.DataBase64, name);
            Assert.AreEqual(original.Digest, after.Digest, name);
        }
    }

    [TestMethod]
    public void UnsupportedResourceListOrUnknownRegistryType_IsRejectedAndValueIsNotDeleted()
    {
        using var area = new RegistryTestArea();
        using (var key = area.CreateKey())
        {
            Assert.AreEqual(0, RegSetValueExW(key.Handle, "resource-list", 0, 8 /* REG_RESOURCE_LIST */, new byte[] { 1, 2, 3, 4 }, 4));
            Assert.AreEqual(0, RegSetValueExW(key.Handle, "unknown-type", 0, 0x1234, new byte[] { 5, 6, 7 }, 3));
        }
        var engine = area.Engine;

        var resource = Assert.ThrowsExactly<HostSecurityException>(() =>
            engine.Capture(RegistryTargetKind.Value, area.ValueLocator("resource-list")));
        Assert.AreEqual("UNSUPPORTED_REGISTRY_TYPE", resource.Code);
        var unknown = Assert.ThrowsExactly<HostSecurityException>(() =>
            engine.Capture(RegistryTargetKind.Value, area.ValueLocator("unknown-type")));
        Assert.AreEqual("UNSUPPORTED_REGISTRY_TYPE", unknown.Code);

        using var check = area.OpenKey();
        CollectionAssert.Contains(check.GetValueNames(), "resource-list");
        CollectionAssert.Contains(check.GetValueNames(), "unknown-type");
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int RegSetValueExW(SafeRegistryHandle hKey, string? valueName, uint reserved, uint type, byte[] data, uint dataLength);
}

/// <summary>Only touches one generated key under HKCU\Software\BCU-agent-tests, always removed in Dispose.</summary>
internal sealed class RegistryTestArea : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bcu-registry-tests", Guid.NewGuid().ToString("N"));
    public string RelativeKey { get; }
    public string KeyUnderTest => @"HKEY_CURRENT_USER\" + RelativeKey;
    private string BackupRoot { get; }

    public RegistryTestArea()
    {
        RelativeKey = @"Software\BCU-agent-tests\" + Guid.NewGuid().ToString("N");
        BackupRoot = Path.Combine(_root, "backup");
        Directory.CreateDirectory(BackupRoot);
    }

    public RegistryQuarantineEngine Engine => new(BackupRoot, KeyUnderTest);
    public RegistryKey CreateKey() => Registry.CurrentUser.CreateSubKey(RelativeKey, writable: true)!;
    public RegistryKey OpenKey() => Registry.CurrentUser.OpenSubKey(RelativeKey, writable: true)!;
    public string ValueLocator(string name) => RegistryQuarantineEngine.CreateValueLocator(KeyUnderTest, name);
    public string KeyLocator => RegistryQuarantineEngine.CreateKeyLocator(KeyUnderTest);

    public void Dispose()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(RelativeKey, throwOnMissingSubKey: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
