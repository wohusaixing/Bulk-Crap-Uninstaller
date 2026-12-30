/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BCU_agent;

public sealed record SignatureEvidence(string Status, string? SignerSubject, string? Detail);

public interface ISignatureVerifier
{
    SignatureEvidence Inspect(string filePath);
}

/// <summary>
/// Checks the Authenticode signature with WinVerifyTrust. It is used only as evidence for the
/// human/AI install decision; it is never treated as a substitute for the user's confirmation.
/// </summary>
public sealed class AuthenticodeVerifier : ISignatureVerifier
{
    private static Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public SignatureEvidence Inspect(string filePath)
    {
        if (!OperatingSystem.IsWindows())
            return new SignatureEvidence("unknown", null, "Authenticode verification is Windows-only.");

        string? subject = null;
        var hasEmbeddedCertificate = false;
        try
        {
            var certificate = X509Certificate.CreateFromSignedFile(filePath);
            hasEmbeddedCertificate = true;
            using var certificate2 = new X509Certificate2(certificate);
            subject = certificate2.Subject;
        }
        catch (CryptographicException)
        {
            // No embedded signer certificate. WinVerifyTrust can still validate catalog signatures.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SignatureEvidence("unknown", null, ex.Message);
        }

        var trustResult = Verify(filePath, out var detail);
        return trustResult == 0
            ? new SignatureEvidence("valid", subject ?? "(catalog-signed; no embedded certificate)", "WinVerifyTrust returned success.")
            : hasEmbeddedCertificate
                ? new SignatureEvidence("invalid", subject, detail ?? $"WinVerifyTrust returned 0x{trustResult:X8}.")
                : new SignatureEvidence("unsigned", null, "No trusted embedded or catalog Authenticode signature was found. " + detail);
    }

    private static uint Verify(string filePath, out string? detail)
    {
        detail = null;
        var fileInfo = new WinTrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            pcwszFilePath = filePath
        };
        var fileInfoSize = Marshal.SizeOf<WinTrustFileInfo>();
        var fileInfoPtr = Marshal.AllocHGlobal(fileInfoSize);
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            var trustData = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                dwProvFlags = 0,
                dwUIContext = 0
            };

            var result = WinVerifyTrust(IntPtr.Zero, ref WinTrustActionGenericVerifyV2, ref trustData);
            trustData.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref WinTrustActionGenericVerifyV2, ref trustData);
            if (result != 0)
                detail = $"WinVerifyTrust returned 0x{result:X8}.";
            return result;
        }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPtr);
            Marshal.FreeHGlobal(fileInfoPtr);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, ref Guid actionId, ref WinTrustData data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
