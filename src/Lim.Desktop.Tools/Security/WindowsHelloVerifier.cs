using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Lim.Desktop.Tools.Security;

public sealed record ConsentVerificationResult(bool Verified, string? ErrorMessage = null);

public interface IUserConsentVerifier
{
    Task<bool> IsAvailableAsync(CancellationToken ct = default);
    Task<ConsentVerificationResult> VerifyAsync(nint ownerHwnd, string promptMessage, CancellationToken ct = default);
}

public sealed class WindowsHelloVerifier : IUserConsentVerifier
{
    private delegate int CheckAvailabilityFn(nint self, out nint asyncOp);
    private delegate int RequestVerificationForWindowFn(nint self, nint hwnd, nint hMessage, ref Guid riid, out nint asyncOp);
    private delegate int GetAsyncStatusFn(nint self, out int status);
    private delegate int GetIntResultFn(nint self, out int result);

    private const string RuntimeClassName = "Windows.Security.Credentials.UI.UserConsentVerifier";
    private static readonly Guid IidStatics = new("AF4F3F91-564C-4DDC-B8B5-973447627C65");
    private static readonly Guid IidInterop = new("39E050C3-4E74-441A-8DC0-B81104DF949C");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IidOpVerificationResult = ComputeParameterizedIid("enum(Windows.Security.Credentials.UI.UserConsentVerificationResult;i4)");

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, int length, out nint hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            nint factory = GetActivationFactory(IidStatics);
            try
            {
                int hr = GetVtableDelegate<CheckAvailabilityFn>(factory, 6)(factory, out nint op);
                if (hr < 0)
                {
                    return false;
                }

                int availability = await AwaitIntAsyncOperation(op, ct);
                return availability == 0; // UserConsentVerifierAvailability.Available
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        catch
        {
            return false;
        }
    }

    public async Task<ConsentVerificationResult> VerifyAsync(nint ownerHwnd, string promptMessage, CancellationToken ct = default)
    {
        try
        {
            nint factory = GetActivationFactory(IidInterop);
            WindowsCreateString(promptMessage, promptMessage.Length, out nint hMsg);
            try
            {
                Guid riid = IidOpVerificationResult;
                int hr = GetVtableDelegate<RequestVerificationForWindowFn>(factory, 6)(factory, ownerHwnd, hMsg, ref riid, out nint op);
                if (hr < 0)
                {
                    return new ConsentVerificationResult(false, $"Không mở được hộp thoại Windows Hello (0x{hr:X8}).");
                }

                int result = await AwaitIntAsyncOperation(op, ct);
                return result switch
                {
                    0 => new ConsentVerificationResult(true),
                    1 => new ConsentVerificationResult(false, "Thiết bị chưa bật Windows Hello / PIN."),
                    2 => new ConsentVerificationResult(false, "Không hỗ trợ xác thực Windows Hello."),
                    3 => new ConsentVerificationResult(false, "Xác thực sinh trắc học bị khoá bởi chính sách."),
                    4 => new ConsentVerificationResult(false, "Thiết bị đang bận."),
                    5 => new ConsentVerificationResult(false, "Quá số lần thử xác thực."),
                    6 => new ConsentVerificationResult(false, "Người dùng đã huỷ xác thực Windows Hello."),
                    _ => new ConsentVerificationResult(false, "Xác thực Windows Hello không thành công.")
                };
            }
            finally
            {
                WindowsDeleteString(hMsg);
                Marshal.Release(factory);
            }
        }
        catch (OperationCanceledException)
        {
            return new ConsentVerificationResult(false, "Đã huỷ xác thực.");
        }
        catch (Exception ex)
        {
            return new ConsentVerificationResult(false, ex.Message);
        }
    }

    private static nint GetActivationFactory(Guid iid)
    {
        RoInitialize(1);
        WindowsCreateString(RuntimeClassName, RuntimeClassName.Length, out nint hClass);
        try
        {
            int hr = RoGetActivationFactory(hClass, ref iid, out nint factory);
            Marshal.ThrowExceptionForHR(hr);
            return factory;
        }
        finally
        {
            WindowsDeleteString(hClass);
        }
    }

    private static async Task<int> AwaitIntAsyncOperation(nint op, CancellationToken ct)
    {
        Guid iidInfo = IidAsyncInfo;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(op, in iidInfo, out nint info));
        try
        {
            GetAsyncStatusFn getStatus = GetVtableDelegate<GetAsyncStatusFn>(info, 7);
            while (true)
            {
                Marshal.ThrowExceptionForHR(getStatus(info, out int status));
                if (status == 1) // Completed
                {
                    break;
                }

                if (status >= 2) // Canceled or Error
                {
                    return -1;
                }

                await Task.Delay(80, ct);
            }

            Marshal.ThrowExceptionForHR(GetVtableDelegate<GetIntResultFn>(op, 8)(op, out int result));
            return result;
        }
        finally
        {
            Marshal.Release(info);
            Marshal.Release(op);
        }
    }

    private static T GetVtableDelegate<T>(nint comPtr, int slot) where T : Delegate
    {
        nint vtable = Marshal.ReadIntPtr(comPtr);
        nint fnPtr = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }

    private static Guid ComputeParameterizedIid(string typeSignature)
    {
        // RFC 4122 UUID v5 over WinRT pinterface namespace for IAsyncOperation<T>
        string signature = $"pinterface({{9fc2b0bb-e446-44e2-aa61-9cab8f636af2}};{typeSignature})";
        byte[] ns = new Guid("11f47ad5-7b73-42c0-abae-878b1e16adee").ToByteArray();
        SwapGuidByteOrder(ns);

        byte[] payload = [.. ns, .. Encoding.UTF8.GetBytes(signature)];
        byte[] hash = SHA1.HashData(payload);
        byte[] guidBytes = new byte[16];
        Array.Copy(hash, guidBytes, 16);
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        SwapGuidByteOrder(guidBytes);
        return new Guid(guidBytes);
    }

    private static void SwapGuidByteOrder(byte[] bytes)
    {
        Array.Reverse(bytes, 0, 4);
        Array.Reverse(bytes, 4, 2);
        Array.Reverse(bytes, 6, 2);
    }
}
