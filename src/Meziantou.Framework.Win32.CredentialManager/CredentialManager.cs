using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.Security.Credentials;

namespace Meziantou.Framework.Win32;

/// <summary>Provides methods to manage credentials in the Windows Credential Manager.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Framework.Win32.CredentialManagerConsole/ReadmeExamples.cs" ref:region="CredentialManager_Usage" ref:dedent="true">
/// // Save the credential to the credential manager
/// CredentialManager.WriteCredential(
///     applicationName: "CredentialManagerTests",
///     userName: "meziantou",
///     secret: "Pa$$w0rd",
///     comment: "Test",
///     persistence: CredentialPersistence.LocalMachine);
///
/// // Get a credential from the credential manager.
/// // ReadCredential returns null when no such credential exists.
/// var cred = CredentialManager.ReadCredential(applicationName: "CredentialManagerTests");
/// if (cred is not null)
/// {
///     Console.WriteLine(cred.UserName);
///     Console.WriteLine(cred.Password);
/// }
///
/// // Delete a credential from the credential manager.
/// // DeleteCredential throws Win32Exception when no such credential exists.
/// CredentialManager.DeleteCredential(applicationName: "CredentialManagerTests");
/// </code>
/// </example>
[SupportedOSPlatform("windows5.1.2600")]
public static class CredentialManager
{
    /// <summary>Reads a credential from the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <returns>The credential, or <see langword="null"/> when no such credential exists.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="applicationName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="applicationName"/> contains a null character.</exception>
    /// <exception cref="Win32Exception">Thrown when the credential cannot be read, for instance because the logon session has no credential store.</exception>
    public static Credential? ReadCredential(string applicationName)
    {
        return ReadCredential(applicationName, CredentialType.Generic);
    }

    /// <summary>Reads a credential from the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <param name="type">The type of the credential.</param>
    /// <returns>The credential, or <see langword="null"/> when no such credential exists.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="applicationName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="applicationName"/> contains a null character.</exception>
    /// <exception cref="Win32Exception">Thrown when the credential cannot be read, for instance because the logon session has no credential store.</exception>
    public static Credential? ReadCredential(string applicationName, CredentialType type)
    {
        unsafe
        {
            ArgumentNullException.ThrowIfNull(applicationName);
            ThrowIfContainsNullCharacter(applicationName);

            var read = PInvoke.CredRead(applicationName, (CRED_TYPE)type, out var handle);

            // Disposing the handle can change the last error
            var lastError = read ? 0 : Marshal.GetLastWin32Error();
            using (handle)
            {
                if (read)
                {
                    var credential = handle.DangerousValue;
                    try
                    {
                        return ReadCredential(credential);
                    }
                    finally
                    {
                        ClearSecrets(&credential, count: 1);
                    }
                }
            }

            if (lastError == (int)WIN32_ERROR.ERROR_NOT_FOUND)
                return null;

            throw new Win32Exception(lastError);
        }
    }

    // Windows reads a text up to its first null character: the name could be the one of another credential
    private static void ThrowIfContainsNullCharacter(string? value, [CallerArgumentExpression(nameof(value))] string? parameterName = null)
    {
        if (value is not null && value.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The value contains a null character", parameterName);
    }

    /// <summary>Clears the secrets of native credentials: CredFree releases their memory without erasing it.</summary>
    internal static unsafe void ClearSecrets(CREDENTIALW** credentials, uint count)
    {
        unsafe
        {
            for (uint i = 0; i < count; i++)
            {
                var credential = credentials[i];
                if (credential->CredentialBlob is not null)
                {
                    NativeMemory.Clear(credential->CredentialBlob, credential->CredentialBlobSize);
                }
            }
        }
    }

    private static unsafe Credential ReadCredential(CREDENTIALW* credential)
    {
        unsafe
        {
            var applicationName = credential->TargetName.ToString();
            Debug.Assert(applicationName is not null);

            var userName = credential->UserName.ToString();
            var comment = credential->Comment.ToString();
            if (credential->CredentialBlob is null)
                return new Credential((CredentialType)credential->Type, applicationName, userName, password: null, comment);

            // Keep the blob verbatim. It is only text by convention: for Generic credentials the writing application
            // decides the layout, so decoding it as UTF-16 here would lose a trailing odd byte and mangle binary data.
            var secret = new ReadOnlySpan<byte>(credential->CredentialBlob, (int)credential->CredentialBlobSize).ToArray();
            return new Credential((CredentialType)credential->Type, applicationName, userName, secret, comment);
        }
    }

    /// <summary>Writes a credential to the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <param name="userName">The username.</param>
    /// <param name="secret">The password or secret.</param>
    /// <param name="persistence">The persistence option for the credential.</param>
    public static void WriteCredential(string applicationName, string userName, string secret, CredentialPersistence persistence)
    {
        WriteCredential(applicationName, userName, secret, comment: null, persistence, CredentialType.Generic);
    }

    /// <summary>Writes a credential to the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <param name="userName">The username.</param>
    /// <param name="secret">The password or secret.</param>
    /// <param name="persistence">The persistence option for the credential.</param>
    /// <param name="type">The type of the credential.</param>
    public static void WriteCredential(string applicationName, string userName, string secret, CredentialPersistence persistence, CredentialType type)
    {
        WriteCredential(applicationName, userName, secret, comment: null, persistence, type);
    }

    /// <summary>Writes a credential to the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <param name="userName">The username.</param>
    /// <param name="secret">The password or secret.</param>
    /// <param name="comment">An optional comment describing the credential.</param>
    /// <param name="persistence">The persistence option for the credential.</param>
    public static void WriteCredential(string applicationName, string userName, string secret, string? comment, CredentialPersistence persistence)
    {
        WriteCredential(applicationName, userName, secret, comment, persistence, CredentialType.Generic);
    }

    /// <summary>Writes a credential to the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <param name="userName">The username.</param>
    /// <param name="secret">The password or secret.</param>
    /// <param name="comment">An optional comment describing the credential.</param>
    /// <param name="persistence">The persistence option for the credential.</param>
    /// <param name="type">The type of the credential.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="applicationName"/>, <paramref name="userName"/>, or <paramref name="secret"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="applicationName"/>, <paramref name="userName"/>, or <paramref name="comment"/> contains a null character.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="secret"/> exceeds 2560 bytes, when <paramref name="comment"/> exceeds 255 characters, or when <paramref name="type"/> is not <see cref="CredentialType.Generic"/> or <see cref="CredentialType.DomainPassword"/>.</exception>
    public static void WriteCredential(string applicationName, string userName, string secret, string? comment, CredentialPersistence persistence, CredentialType type)
    {
        ArgumentNullException.ThrowIfNull(applicationName);

        ArgumentNullException.ThrowIfNull(userName);

        ArgumentNullException.ThrowIfNull(secret);

        ThrowIfContainsNullCharacter(applicationName);
        ThrowIfContainsNullCharacter(userName);
        ThrowIfContainsNullCharacter(comment);

        // CRED_MAX_CREDENTIAL_BLOB_SIZE is 5*512 since Windows 7. The 512-byte limit only applied to XP and Vista,
        // which no supported target framework can run on.
        var secretLength = secret.Length * UnicodeEncoding.CharSize;
        if (secretLength > 2560)
            throw new ArgumentOutOfRangeException(nameof(secret), "The secret message has exceeded 2560 bytes.");

        if (comment is not null)
        {
            // CRED_MAX_STRING_LENGTH is 256, including the terminating null character
            if (comment.Length > 255)
                throw new ArgumentOutOfRangeException(nameof(comment), "The comment message has exceeded 255 characters.");
        }

        if (type is not (CredentialType.Generic or CredentialType.DomainPassword))
        {
            throw new ArgumentOutOfRangeException(nameof(type), $"Only {nameof(CredentialType)}.{nameof(CredentialType.Generic)} and {nameof(CredentialType)}.{nameof(CredentialType.DomainPassword)} is supported");
        }

        fixed (char* applicationNamePtr = applicationName)
        fixed (char* userNamePtr = userName)
        fixed (char* commentPtr = comment)
        fixed (char* secretPtr = secret)
        {
            var credential = new CREDENTIALW
            {
                AttributeCount = 0u,
                Attributes = null,
                Comment = commentPtr,
                TargetAlias = default,
                Type = (CRED_TYPE)type,
                Persist = (CRED_PERSIST)persistence,
                CredentialBlobSize = (uint)secretLength,
                TargetName = applicationNamePtr,
                CredentialBlob = (byte*)secretPtr,
                UserName = userNamePtr,
            };

            var written = PInvoke.CredWrite(in credential, Flags: 0);
            if (!written)
            {
                var lastError = Marshal.GetLastWin32Error();
                throw new Win32Exception(lastError, $"CredWrite failed with the error code {lastError.ToString(CultureInfo.InvariantCulture)}.");
            }
        }
    }

    /// <summary>Deletes a credential from the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    public static void DeleteCredential(string applicationName)
    {
        DeleteCredential(applicationName, CredentialType.Generic);
    }

    /// <summary>Deletes a credential from the Windows Credential Manager.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <param name="type">The type of the credential.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="applicationName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="applicationName"/> contains a null character.</exception>
    /// <exception cref="Win32Exception">Thrown when no such credential exists, or when the credential cannot be deleted. Use <see cref="TryDeleteCredential(string, CredentialType)"/> to ignore a missing credential.</exception>
    public static void DeleteCredential(string applicationName, CredentialType type)
    {
        ArgumentNullException.ThrowIfNull(applicationName);
        ThrowIfContainsNullCharacter(applicationName);

        var success = PInvoke.CredDelete(applicationName, (CRED_TYPE)type);
        if (!success)
        {
            var lastError = Marshal.GetLastWin32Error();
            throw new Win32Exception(lastError);
        }
    }

    /// <summary>Deletes a credential from the Windows Credential Manager if it exists.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <returns><see langword="true"/> if the credential was deleted; <see langword="false"/> if no such credential exists.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="applicationName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="applicationName"/> contains a null character.</exception>
    /// <exception cref="Win32Exception">Thrown when the credential exists but cannot be deleted.</exception>
    public static bool TryDeleteCredential(string applicationName)
    {
        return TryDeleteCredential(applicationName, CredentialType.Generic);
    }

    /// <summary>Deletes a credential from the Windows Credential Manager if it exists.</summary>
    /// <param name="applicationName">The name that identifies the credential.</param>
    /// <param name="type">The type of the credential.</param>
    /// <returns><see langword="true"/> if the credential was deleted; <see langword="false"/> if no such credential exists.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="applicationName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="applicationName"/> contains a null character.</exception>
    /// <exception cref="Win32Exception">Thrown when the credential exists but cannot be deleted.</exception>
    public static bool TryDeleteCredential(string applicationName, CredentialType type)
    {
        ArgumentNullException.ThrowIfNull(applicationName);
        ThrowIfContainsNullCharacter(applicationName);

        if (PInvoke.CredDelete(applicationName, (CRED_TYPE)type))
            return true;

        var lastError = Marshal.GetLastWin32Error();
        if (lastError == (int)WIN32_ERROR.ERROR_NOT_FOUND)
            return false;

        throw new Win32Exception(lastError);
    }

    /// <summary>Enumerates all credentials from the Windows Credential Manager.</summary>
    /// <returns>A read-only list of credentials, or an empty list when the credential set is empty.</returns>
    public static IReadOnlyList<Credential> EnumerateCredentials()
    {
        return EnumerateCredentials(filter: null);
    }

    /// <summary>Enumerates credentials from the Windows Credential Manager that match the specified filter.</summary>
    /// <param name="filter">A filter string that supports wildcards. Pass <see langword="null"/> or "*" to enumerate all credentials.</param>
    /// <returns>A read-only list of credentials matching the filter, or an empty list when no credential matches.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="filter"/> contains a null character.</exception>
    public static IReadOnlyList<Credential> EnumerateCredentials(string? filter)
    {
        unsafe
        {
            ThrowIfContainsNullCharacter(filter);

            var count = 0u;
            CREDENTIALW** credentials = default;
            fixed (char* filterLocal = filter)
            {
                var ret = PInvoke.CredEnumerate(filterLocal, Flags: default, &count, &credentials);
                try
                {
                    if (!ret)
                    {
                        var lastError = Marshal.GetLastWin32Error();

                        // CredEnumerate reports an empty result set as a failure. This is not an error for the caller.
                        if (lastError == (int)WIN32_ERROR.ERROR_NOT_FOUND)
                            return [];

                        throw new Win32Exception(lastError);
                    }

                    var result = new Credential[count];
                    for (uint i = 0; i < count; i++)
                    {
                        result[i] = ReadCredential(credentials[i]);
                    }

                    return result;
                }
                finally
                {
                    if (credentials is not null)
                    {
                        ClearSecrets(credentials, count);
                        PInvoke.CredFree(credentials);
                    }
                }
            }
        }
    }

    /// <summary>Prompts the user for credentials using a console-based interface.</summary>
    /// <param name="target">The name of the target for the credentials.</param>
    /// <param name="userName">An optional default username.</param>
    /// <param name="saveCredential">Specifies whether the user is asked to save the credentials. The console prompt has no default answer to show, so <see cref="CredentialSaveOption.Selected"/> and <see cref="CredentialSaveOption.Unselected"/> ask the same question.</param>
    /// <remarks>
    /// The prompt never stores the credentials, whatever the user answers: <see cref="CredentialResult.CredentialSaved"/> gives the answer,
    /// and the application writes the credential itself. The user is always asked, even when a credential exists for <paramref name="target"/>.
    /// </remarks>
    /// <returns>A <see cref="CredentialResult"/> containing the entered credentials, or <see langword="null"/> if the user cancelled the prompt.</returns>
    /// <exception cref="Win32Exception">Thrown when the prompt fails.</exception>
    public static CredentialResult? PromptForCredentialsConsole(string target, string? userName = null, CredentialSaveOption saveCredential = CredentialSaveOption.Unselected)
    {
        unsafe
        {
            var userId = new char[(int)PInvoke.CREDUI_MAX_USERNAME_LENGTH + 1]; // Include the null-terminating character
            userId[0] = '\0';
            var userPassword = new char[(int)PInvoke.CREDUI_MAX_USERNAME_LENGTH + 1];
            userPassword[0] = '\0';

            if (!string.IsNullOrEmpty(userName))
            {
                if (userName.Length >= PInvoke.CREDUI_MAX_USERNAME_LENGTH)
                    throw new ArgumentException("userName must be less than " + PInvoke.CREDUI_MAX_USERNAME_LENGTH + " characters", nameof(userName));

                userName.AsSpan().CopyTo(userId);
                userId[userName.Length] = '\0';
            }

            BOOL save = saveCredential == CredentialSaveOption.Selected;
            var flags = GetConsolePromptFlags(saveCredential);

            try
            {
                fixed (char* targetPtr = target)
                fixed (char* userIdPtr = userId)
                fixed (char* passwordPtr = userPassword)
                {
                    var error = (WIN32_ERROR)PInvoke.CredUICmdLinePromptForCredentials(targetPtr, (SecHandle*)null, 0u, userIdPtr, (uint)userId.Length, passwordPtr, (uint)userPassword.Length, &save, flags);
                    if (error is WIN32_ERROR.ERROR_CANCELLED)
                        return null;

                    if (error is not WIN32_ERROR.NO_ERROR)
                        throw new Win32Exception((int)error);

                    fixed (char* userBuilder = new char[(int)PInvoke.CREDUI_MAX_USERNAME_LENGTH + 1])
                    fixed (char* domainBuilder = new char[(int)PInvoke.CREDUI_MAX_USERNAME_LENGTH + 1])
                    {
                        var credentialSaved = saveCredential == CredentialSaveOption.Hidden ? CredentialSaveOption.Hidden : (save ? CredentialSaveOption.Selected : CredentialSaveOption.Unselected);

                        error = PInvoke.CredUIParseUserName(new PWSTR(userIdPtr), userBuilder, PInvoke.CREDUI_MAX_USERNAME_LENGTH + 1, domainBuilder, PInvoke.CREDUI_MAX_USERNAME_LENGTH + 1);
                        return error switch
                        {
                            WIN32_ERROR.NO_ERROR or WIN32_ERROR.DNS_ERROR_RCODE_NO_ERROR => new CredentialResult(new PWSTR(userBuilder).ToString(), new PWSTR(passwordPtr).ToString(), new PWSTR(domainBuilder).ToString(), credentialSaved),
                            WIN32_ERROR.ERROR_INVALID_ACCOUNT_NAME => new CredentialResult(new PWSTR(userIdPtr).ToString(), new PWSTR(passwordPtr).ToString(), domain: null, credentialSaved),
                            WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER => throw new Win32Exception((int)error, "Insufficient buffer"),
                            WIN32_ERROR.ERROR_INVALID_PARAMETER => throw new Win32Exception((int)error, "Invalid parameter"),
                            _ => throw new Win32Exception((int)error),
                        };
                    }
                }
            }
            finally
            {
                // The password the user typed is still sitting in these buffers.
                Array.Clear(userId);
                Array.Clear(userPassword);
            }
        }
    }

    internal static CREDUI_FLAGS GetConsolePromptFlags(CredentialSaveOption saveCredential)
    {
        // DO_NOT_PERSIST: the application stores the credential, not Windows.
        // ALWAYS_SHOW_UI: without it, Windows can return a credential that already exists for the target without asking the user.
        var flags = CREDUI_FLAGS.CREDUI_FLAGS_COMPLETE_USERNAME
            | CREDUI_FLAGS.CREDUI_FLAGS_EXCLUDE_CERTIFICATES
            | CREDUI_FLAGS.CREDUI_FLAGS_GENERIC_CREDENTIALS
            | CREDUI_FLAGS.CREDUI_FLAGS_DO_NOT_PERSIST
            | CREDUI_FLAGS.CREDUI_FLAGS_ALWAYS_SHOW_UI;

        if (saveCredential is not CredentialSaveOption.Hidden)
        {
            flags |= CREDUI_FLAGS.CREDUI_FLAGS_SHOW_SAVE_CHECK_BOX;
        }

        return flags;
    }

    /// <summary>Prompts the user for credentials using a Windows dialog.</summary>
    /// <param name="owner">The handle of the parent window.</param>
    /// <param name="messageText">The message text to display in the dialog.</param>
    /// <param name="captionText">The caption text to display in the dialog.</param>
    /// <param name="userName">An optional default username.</param>
    /// <param name="saveCredential">Specifies whether the save checkbox should be displayed and its default state.</param>
    /// <returns>A <see cref="CredentialResult"/> if the user entered credentials; <see langword="null"/> if the user cancelled the prompt.</returns>
    /// <exception cref="Win32Exception">Thrown when the prompt fails, or when the credentials it returned cannot be read.</exception>
    [SupportedOSPlatform("windows6.0.6000")]
    public static CredentialResult? PromptForCredentials(IntPtr owner, string? messageText, string? captionText, string? userName, CredentialSaveOption saveCredential)
    {
        return PromptForCredentials(owner, messageText, captionText, userName, password: null, saveCredential, CredentialErrorCode.None);
    }

    /// <summary>Prompts the user for credentials using a Windows dialog.</summary>
    /// <param name="owner">The handle of the parent window.</param>
    /// <param name="messageText">The message text to display in the dialog.</param>
    /// <param name="captionText">The caption text to display in the dialog.</param>
    /// <param name="userName">An optional default username.</param>
    /// <param name="password">An optional default password.</param>
    /// <param name="saveCredential">Specifies whether the save checkbox should be displayed and its default state.</param>
    /// <returns>A <see cref="CredentialResult"/> if the user entered credentials; <see langword="null"/> if the user cancelled the prompt.</returns>
    /// <exception cref="Win32Exception">Thrown when the prompt fails, or when the credentials it returned cannot be read.</exception>
    [SupportedOSPlatform("windows6.0.6000")]
    public static CredentialResult? PromptForCredentials(IntPtr owner, string? messageText, string? captionText, string? userName, string? password, CredentialSaveOption saveCredential)
    {
        return PromptForCredentials(owner, messageText, captionText, userName, password, saveCredential, CredentialErrorCode.None);
    }

    /// <summary>Prompts the user for credentials using a Windows dialog.</summary>
    /// <param name="owner">The handle of the parent window.</param>
    /// <param name="messageText">The message text to display in the dialog.</param>
    /// <param name="captionText">The caption text to display in the dialog.</param>
    /// <param name="userName">An optional default username.</param>
    /// <param name="password">An optional default password.</param>
    /// <param name="saveCredential">Specifies whether the save checkbox should be displayed and its default state.</param>
    /// <param name="error">Specifies an error code to display an error message.</param>
    /// <returns>A <see cref="CredentialResult"/> if the user entered credentials; <see langword="null"/> if the user cancelled the prompt.</returns>
    /// <exception cref="Win32Exception">Thrown when the prompt fails, or when the credentials it returned cannot be read.</exception>
    [SupportedOSPlatform("windows6.0.6000")]
    public static CredentialResult? PromptForCredentials(IntPtr owner = default, string? messageText = null, string? captionText = null, string? userName = null, string? password = null, CredentialSaveOption saveCredential = CredentialSaveOption.Unselected, CredentialErrorCode error = CredentialErrorCode.None)
    {
        unsafe
        {
            fixed (char* messageTextPtr = messageText)
            fixed (char* captionTextPtr = captionText)
            {
                var credUI = new CREDUI_INFOW
                {
                    cbSize = (uint)Marshal.SizeOf<CREDUI_INFOW>(),
                    hwndParent = (HWND)owner,
                    pszMessageText = messageTextPtr,
                    pszCaptionText = captionTextPtr,
                    hbmBanner = HBITMAP.Null,
                };

                BOOL save = saveCredential == CredentialSaveOption.Selected;

                // Setup the flags and variables
                var errorcode = error switch
                {
                    CredentialErrorCode.LogonFailure => (uint)WIN32_ERROR.ERROR_LOGON_FAILURE,
                    _ => 0u
                };

                var flags = CREDUIWIN_FLAGS.CREDUIWIN_GENERIC | CREDUIWIN_FLAGS.CREDUIWIN_ENUMERATE_CURRENT_USER;
                if (saveCredential != CredentialSaveOption.Hidden)
                {
                    flags |= CREDUIWIN_FLAGS.CREDUIWIN_CHECKBOX;
                }

                // Prefill username
                GetInputBuffer(userName, password, out var inCredBuffer, out var inCredSize);

                // Setup the flags and variables
                uint authPackage = 0;
                void* outCredBuffer = default;
                uint outCredBufferSize = default;
                uint result;
                try
                {
                    result = PInvoke.CredUIPromptForWindowsCredentials(
                        &credUI,
                        errorcode,
                        &authPackage,
                        inCredBuffer,
                        inCredSize,
                        &outCredBuffer,
                        &outCredBufferSize,
                        &save,
                        flags);
                }
                finally
                {
                    ClearAndFreeCoTaskMem(inCredBuffer, inCredSize);
                }

                if (result == (uint)WIN32_ERROR.ERROR_CANCELLED)
                    return null;

                if (result != (uint)WIN32_ERROR.NO_ERROR)
                    throw new Win32Exception((int)result);

                if (!GetCredentialsFromOutputBuffer(outCredBuffer, outCredBufferSize, out userName, out password, out var domain))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The credentials returned by the prompt could not be read.");

                var credentialSaved = saveCredential is CredentialSaveOption.Hidden ? CredentialSaveOption.Hidden : (save ? CredentialSaveOption.Selected : CredentialSaveOption.Unselected);
                return new CredentialResult(userName, password, domain, credentialSaved);
            }
        }
    }

    [SupportedOSPlatform("windows6.0.6000")]
    internal static unsafe void GetInputBuffer(string? user, string? password, out byte* inCredBuffer, out uint inCredSize)
    {
        unsafe
        {
            if (!string.IsNullOrEmpty(user))
            {
                fixed (char* userPtr = user)
                fixed (char* passwordPtr = password ?? "")
                fixed (uint* inCredSizePtr = &inCredSize)
                {
                    // Ask for the required size first. A user name and password can need more than 1500 bytes, so a
                    // fixed buffer is not enough for every valid input.
                    inCredSize = 0;
                    PInvoke.CredPackAuthenticationBuffer(default, userPtr, passwordPtr, pPackedCredentials: null, inCredSizePtr);
                    if (inCredSize > 0)
                    {
                        // The call below can change inCredSize when it fails
                        var allocatedSize = inCredSize;
                        inCredBuffer = (byte*)Marshal.AllocCoTaskMem((int)allocatedSize);
                        if (PInvoke.CredPackAuthenticationBuffer(default, userPtr, passwordPtr, inCredBuffer, inCredSizePtr))
                            return;

                        // Do not leave the partially packed credential behind.
                        ClearAndFreeCoTaskMem(inCredBuffer, allocatedSize);
                    }
                }
            }

            inCredBuffer = null;
            inCredSize = 0;
        }
    }

    [SupportedOSPlatform("windows6.0.6000")]
    internal static unsafe bool GetCredentialsFromOutputBuffer(void* outCredBuffer, uint outCredSize, [NotNullWhen(returnValue: true)] out string? userName, [NotNullWhen(returnValue: true)] out string? password, [NotNullWhen(returnValue: true)] out string? domain)
    {
        unsafe
        {
            // The lengths CredUnPackAuthenticationBuffer reports include the terminating null, so leave room for it.
            const uint BufferLength = PInvoke.CREDUI_MAX_USERNAME_LENGTH + 1;
            var maxUserName = BufferLength;
            var maxDomain = BufferLength;
            var maxPassword = BufferLength;
            Span<char> usernameBuf = new char[maxUserName];
            Span<char> domainBuf = new char[maxDomain];
            Span<char> passwordBuf = new char[maxPassword];
            try
            {
                var unpacked = Unpack(outCredBuffer, outCredSize, usernameBuf, ref maxUserName, domainBuf, ref maxDomain, passwordBuf, ref maxPassword);
                if (!unpacked && Marshal.GetLastWin32Error() == (int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
                {
                    // The call wrote the sizes it needs into maxUserName/maxDomain/maxPassword. A user name may be up
                    // to CRED_MAX_USERNAME_LENGTH characters, which does not fit the initial buffers.
                    usernameBuf.Clear();
                    domainBuf.Clear();
                    passwordBuf.Clear();

                    usernameBuf = new char[Math.Max(maxUserName, BufferLength)];
                    domainBuf = new char[Math.Max(maxDomain, BufferLength)];
                    passwordBuf = new char[Math.Max(maxPassword, BufferLength)];
                    maxUserName = (uint)usernameBuf.Length;
                    maxDomain = (uint)domainBuf.Length;
                    maxPassword = (uint)passwordBuf.Length;

                    unpacked = Unpack(outCredBuffer, outCredSize, usernameBuf, ref maxUserName, domainBuf, ref maxDomain, passwordBuf, ref maxPassword);
                }

                {
                    if (unpacked)
                    {
                        // Read up to the terminating null rather than trusting the reported lengths. On success they
                        // are not a reliable string length: the user name is reported two characters longer than it
                        // is, and when the credential carries no domain the domain length is left at the buffer size
                        // and the domain buffer is never written to at all.
                        userName = ToStringZero(usernameBuf);
                        password = ToStringZero(passwordBuf);
                        domain = ToStringZero(domainBuf);

                        if (string.IsNullOrWhiteSpace(domain))
                        {
                            var returnCode = PInvoke.CredUIParseUserName(userName, usernameBuf, domainBuf);
                            switch (returnCode)
                            {
                                case WIN32_ERROR.NO_ERROR:
                                    userName = ToStringZero(usernameBuf);
                                    domain = ToStringZero(domainBuf);
                                    break;

                                case WIN32_ERROR.ERROR_INVALID_ACCOUNT_NAME:
                                    break;

                                case WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER:
                                    throw new Win32Exception((int)returnCode, "Insufficient buffer");

                                case WIN32_ERROR.ERROR_INVALID_PARAMETER:
                                    throw new Win32Exception((int)returnCode, "Invalid parameter");

                                default:
                                    throw new Win32Exception((int)returnCode);
                            }
                        }

                        return true;
                    }
                    else
                    {
                        userName = null;
                        password = null;
                        domain = null;
                        return false;
                    }
                }
            }
            finally
            {
                // The password also lives in these managed buffers, so scrubbing only the unmanaged one would leave
                // copies behind. The returned string cannot be scrubbed; that is inherent to the string-based API.
                usernameBuf.Clear();
                domainBuf.Clear();
                passwordBuf.Clear();

                ClearAndFreeCoTaskMem(outCredBuffer, outCredSize);
            }

            static string ToStringZero(ReadOnlySpan<char> buffer)
            {
                var index = buffer.IndexOf('\0');
                return index >= 0 ? buffer.Slice(0, index).ToString() : buffer.ToString();
            }

            static bool Unpack(void* buffer, uint bufferSize, Span<char> user, ref uint userLength, Span<char> domain, ref uint domainLength, Span<char> password, ref uint passwordLength)
            {
                fixed (char* userPtr = user)
                fixed (char* domainPtr = domain)
                fixed (char* passwordPtr = password)
                fixed (uint* userLengthPtr = &userLength)
                fixed (uint* domainLengthPtr = &domainLength)
                fixed (uint* passwordLengthPtr = &passwordLength)
                {
                    return PInvoke.CredUnPackAuthenticationBuffer(default, buffer, bufferSize, new PWSTR(userPtr), userLengthPtr, new PWSTR(domainPtr), domainLengthPtr, new PWSTR(passwordPtr), passwordLengthPtr);
                }
            }
        }
    }

    /// <summary>Frees a buffer that contains a password, without leaving the password in the freed memory.</summary>
    private static unsafe void ClearAndFreeCoTaskMem(void* buffer, uint size)
    {
        if (buffer is null)
            return;

        unsafe
        {
            // Mimics SecureZeroMemory, which is not an exported function
            NativeMemory.Clear(buffer, size);
            Marshal.FreeCoTaskMem((nint)buffer);
        }
    }
}
