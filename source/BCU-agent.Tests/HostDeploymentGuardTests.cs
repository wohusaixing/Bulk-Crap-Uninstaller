/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.AccessControl;
using BCU_agent.Host;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostDeploymentGuardTests
{
    [TestMethod]
    public void WriteLikeRights_DoesNotTreatReadExecuteOrSynchronizeAsWritable()
    {
        Assert.IsFalse(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.ReadAndExecute));
        Assert.IsFalse(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize));
        Assert.IsFalse(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.Read | FileSystemRights.Synchronize));
        Assert.IsFalse(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.ReadAttributes));
        Assert.IsFalse(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.ReadPermissions));
        Assert.IsFalse(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.Synchronize));
        Assert.IsFalse(HostRuntimeGuard.IsWriteLikeRights(0));
    }

    [TestMethod]
    public void WriteLikeRights_DetectsAtomicAndCompositeWritableRights()
    {
        var atomic = new[]
        {
            FileSystemRights.WriteData,
            FileSystemRights.AppendData,
            FileSystemRights.WriteAttributes,
            FileSystemRights.WriteExtendedAttributes,
            FileSystemRights.Delete,
            FileSystemRights.DeleteSubdirectoriesAndFiles,
            FileSystemRights.ChangePermissions,
            FileSystemRights.TakeOwnership,
            FileSystemRights.Write
        };
        foreach (var right in atomic)
            Assert.IsTrue(HostRuntimeGuard.IsWriteLikeRights(right), "Expected write-like: " + right);

        Assert.IsTrue(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.Modify));
        Assert.IsTrue(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.FullControl));
        Assert.IsTrue(HostRuntimeGuard.IsWriteLikeRights(FileSystemRights.ReadAndExecute | FileSystemRights.WriteData));
    }
}
