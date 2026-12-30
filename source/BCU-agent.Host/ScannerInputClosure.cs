/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Reflection;
using UninstallTools;
using UninstallTools.Junk.Containers;

namespace BCU_agent.Host;

/// <summary>
/// Captures the original discovered entries into host-owned copies before third-party code runs.
/// Public scalar/state values and upstream internal scan inputs are copied, including arrays/lists
/// so later mutation of the source's collections cannot change the captured context. Referenced
/// entry objects (startup entries / junk results) are only reachable from this host process; this
/// is not a defense against same-admin memory tampering (already accepted) and is not a durable
/// serialized snapshot.
/// </summary>
public static class ScannerInputClosure
{
    public static IReadOnlyList<ApplicationUninstallerEntry> Capture(IEnumerable<ApplicationUninstallerEntry> original)
    {
        var output = new List<ApplicationUninstallerEntry>();
        foreach (var source in original)
        {
            var clone = new ApplicationUninstallerEntry();
            foreach (var property in typeof(ApplicationUninstallerEntry).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanWrite || property.SetMethod?.IsPublic != true)
                    continue;
                var value = property.GetValue(source);
                if (property.Name == nameof(ApplicationUninstallerEntry.StartupEntries)
                    && value is System.Collections.IEnumerable sequence && value is not string)
                {
                    // Preserve a strongly typed snapshot (e.g. StartupEntryBase[]) assignable to the
                    // original IEnumerable<T> property; object[] is not assignable to it.
                    var elementType = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments()[0] : typeof(object);
                    var items = sequence.Cast<object>().ToList();
                    var copy = Array.CreateInstance(elementType, items.Count);
                    for (var i = 0; i < items.Count; i++) copy.SetValue(items[i], i);
                    value = copy;
                }
                property.SetValue(clone, value);
            }

            const BindingFlags nonPublic = BindingFlags.NonPublic | BindingFlags.Instance;
            var sourceExe = typeof(ApplicationUninstallerEntry).GetField("SortedExecutables", nonPublic)?.GetValue(source) as string[];
            typeof(ApplicationUninstallerEntry).GetField("SortedExecutables", nonPublic)?.SetValue(clone, sourceExe?.ToArray());
            var sourceJunk = typeof(ApplicationUninstallerEntry).GetField("AdditionalJunk", nonPublic)?.GetValue(source) as List<IJunkResult>;
            typeof(ApplicationUninstallerEntry).GetField("AdditionalJunk", nonPublic)?.SetValue(clone, sourceJunk == null ? null : new List<IJunkResult>(sourceJunk));
            output.Add(clone);
        }
        return output;
    }
}
