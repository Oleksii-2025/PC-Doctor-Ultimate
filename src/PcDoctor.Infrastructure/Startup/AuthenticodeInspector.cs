using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;
using PcDoctor.Core.Startup;

namespace PcDoctor.Infrastructure.Startup;

/// <summary>
/// Сведения об исполняемом файле: цифровая подпись (WinVerifyTrust — встроенная подпись
/// или подпись в каталоге Windows), подписант и то, что файл сообщает о себе
/// (компания и описание из ресурса версии). Файл только читается и не запускается.
/// Проверка отзыва сертификатов отключена — проверка не обращается к сети.
/// </summary>
public sealed class AuthenticodeInspector : IExecutableInspector
{
    public bool Exists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public ExecutableInfo Inspect(string path)
    {
        if (!Exists(path))
        {
            return ExecutableInfo.Missing;
        }

        string? company = null;
        string? description = null;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            company = Clean(version.CompanyName);
            description = Clean(version.FileDescription);
        }
        catch (FileNotFoundException)
        {
            return ExecutableInfo.Missing;
        }

        var (status, signedFile) = VerifySignature(path);
        var signer = status == SignatureStatus.Valid && signedFile is not null ? ReadSigner(signedFile) : null;
        return new ExecutableInfo(true, new PublisherInfo(status, signer, company, description));
    }

    /// <returns>Статус и файл, содержащий подпись (сам файл или каталог Windows).</returns>
    internal static (SignatureStatus Status, string? SignedFile) VerifySignature(string path)
    {
        var embedded = Native.VerifyEmbedded(path);
        if (embedded == 0)
        {
            return (SignatureStatus.Valid, path);
        }

        if (embedded is not (Native.TrustENoSignature or Native.TrustESubjectFormUnknown or Native.TrustEProviderUnknown))
        {
            return (SignatureStatus.Invalid, null); // Подпись есть, но недействительна.
        }

        var (catalogResult, catalogFile) = Native.VerifyCatalog(path);
        return catalogResult switch
        {
            0 when catalogFile is not null => (SignatureStatus.Valid, catalogFile),
            null => (SignatureStatus.NotSigned, null),
            _ => (SignatureStatus.Invalid, null),
        };
    }

    private static string? ReadSigner(string signedFile)
    {
        try
        {
            // Сертификат извлекается только после успешной проверки WinVerifyTrust.
#pragma warning disable SYSLIB0057
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(signedFile));
#pragma warning restore SYSLIB0057
            return Clean(certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static class Native
    {
        public const int TrustENoSignature = unchecked((int)0x800B0100);
        public const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
        public const int TrustEProviderUnknown = unchecked((int)0x800B0001);

        private static readonly IntPtr NoUi = new(-1);
        private static Guid _genericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private const uint WtdUiNone = 2;
        private const uint WtdRevokeNone = 0;
        private const uint WtdChoiceFile = 1;
        private const uint WtdChoiceCatalog = 2;
        private const uint WtdStateActionVerify = 1;
        private const uint WtdStateActionClose = 2;
        private const uint WtdRevocationCheckNone = 0x10;
        private const uint WtdCacheOnlyUrlRetrieval = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustFileInfo
        {
            public uint Size;
            public IntPtr FilePath;
            public IntPtr File;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustCatalogInfo
        {
            public uint Size;
            public uint CatalogVersion;
            public IntPtr CatalogFilePath;
            public IntPtr MemberTag;
            public IntPtr MemberFilePath;
            public IntPtr MemberFile;
            public IntPtr CalculatedFileHash;
            public uint CalculatedFileHashSize;
            public IntPtr CatalogContext;
            public IntPtr CatAdmin;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustData
        {
            public uint Size;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr Union;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProvFlags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CatalogInfo
        {
            public uint Size;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string CatalogFile;
        }

        public static int VerifyEmbedded(string path)
        {
            var pathPtr = Marshal.StringToHGlobalUni(path);
            var fileInfo = new WinTrustFileInfo { Size = (uint)Marshal.SizeOf<WinTrustFileInfo>(), FilePath = pathPtr };
            var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
                return Verify(WtdChoiceFile, fileInfoPtr);
            }
            finally
            {
                Marshal.FreeHGlobal(fileInfoPtr);
                Marshal.FreeHGlobal(pathPtr);
            }
        }

        /// <returns>Результат WinVerifyTrust и путь к каталогу; <c>null</c> — файл не найден ни в одном каталоге.</returns>
        public static (int? Result, string? CatalogFile) VerifyCatalog(string path)
        {
            if (!CryptCATAdminAcquireContext2(out var catAdmin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0))
            {
                return (null, null);
            }

            try
            {
                using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                uint hashSize = 0;
                CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, null, 0);
                if (hashSize == 0)
                {
                    return (null, null);
                }

                var hash = new byte[hashSize];
                if (!CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, hash, 0))
                {
                    return (null, null);
                }

                var catInfo = CryptCATAdminEnumCatalogFromHash(catAdmin, hash, hashSize, 0, IntPtr.Zero);
                if (catInfo == IntPtr.Zero)
                {
                    return (null, null);
                }

                try
                {
                    var info = new CatalogInfo { Size = (uint)Marshal.SizeOf<CatalogInfo>(), CatalogFile = string.Empty };
                    if (!CryptCATCatalogInfoFromContext(catInfo, ref info, 0))
                    {
                        return (null, null);
                    }

                    var result = VerifyCatalogMember(path, info.CatalogFile, Convert.ToHexString(hash), hash, catAdmin);
                    return (result, info.CatalogFile);
                }
                finally
                {
                    CryptCATAdminReleaseCatalogContext(catAdmin, catInfo, 0);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (null, null);
            }
            finally
            {
                CryptCATAdminReleaseContext(catAdmin, 0);
            }
        }

        private static int VerifyCatalogMember(string path, string catalogFile, string memberTag, byte[] hash, IntPtr catAdmin)
        {
            var catalogPtr = Marshal.StringToHGlobalUni(catalogFile);
            var tagPtr = Marshal.StringToHGlobalUni(memberTag);
            var pathPtr = Marshal.StringToHGlobalUni(path);
            var hashPtr = Marshal.AllocHGlobal(hash.Length);
            var infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustCatalogInfo>());
            try
            {
                Marshal.Copy(hash, 0, hashPtr, hash.Length);
                var info = new WinTrustCatalogInfo
                {
                    Size = (uint)Marshal.SizeOf<WinTrustCatalogInfo>(),
                    CatalogFilePath = catalogPtr,
                    MemberTag = tagPtr,
                    MemberFilePath = pathPtr,
                    CalculatedFileHash = hashPtr,
                    CalculatedFileHashSize = (uint)hash.Length,
                    CatAdmin = catAdmin,
                };
                Marshal.StructureToPtr(info, infoPtr, false);
                return Verify(WtdChoiceCatalog, infoPtr);
            }
            finally
            {
                Marshal.FreeHGlobal(infoPtr);
                Marshal.FreeHGlobal(hashPtr);
                Marshal.FreeHGlobal(pathPtr);
                Marshal.FreeHGlobal(tagPtr);
                Marshal.FreeHGlobal(catalogPtr);
            }
        }

        private static int Verify(uint unionChoice, IntPtr union)
        {
            var data = new WinTrustData
            {
                Size = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeNone,
                UnionChoice = unionChoice,
                Union = union,
                StateAction = WtdStateActionVerify,
                ProvFlags = WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval,
            };

            var result = WinVerifyTrust(NoUi, ref _genericVerifyV2, ref data);

            // Освобождение состояния проверки; его результат не влияет на итог.
            data.StateAction = WtdStateActionClose;
            _ = WinVerifyTrust(NoUi, ref _genericVerifyV2, ref data);
            return result;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminAcquireContext2(out IntPtr catAdmin, IntPtr subsystem, string hashAlgorithm, IntPtr strongHashPolicy, uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr catAdmin, SafeFileHandle file, ref uint hashSize, byte[]? hash, uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr catAdmin, byte[] hash, uint hashSize, uint flags, IntPtr previousCatInfo);

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATCatalogInfoFromContext(IntPtr catInfo, ref CatalogInfo info, uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr catAdmin, IntPtr catInfo, uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminReleaseContext(IntPtr catAdmin, uint flags);
    }
}
