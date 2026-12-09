using System;
using System.Runtime.InteropServices;

namespace FluentScrobbler.Services
{
    internal static class AudioSessionProbe
    {
        private const int ERender = 0;
        private const int DeviceStateActive = 1;
        private const int ClsCtxAll = 23;
        private const int AudioSessionStateActive = 1;
        private static readonly Guid AudioSessionManager2Iid = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        public static bool IsProcessPlayingAudio(int processId)
        {
            if (processId <= 0) return false;

            IMMDeviceEnumerator? enumerator = null;
            IMMDeviceCollection? devices = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out devices) != 0 || devices == null)
                {
                    return false;
                }

                if (devices.GetCount(out uint deviceCount) != 0 || deviceCount == 0)
                {
                    return false;
                }

                for (uint deviceIndex = 0; deviceIndex < deviceCount; deviceIndex++)
                {
                    IMMDevice? device = null;
                    object? managerObject = null;
                    IAudioSessionEnumerator? sessionEnumerator = null;

                    try
                    {
                        if (devices.Item(deviceIndex, out device) != 0 || device == null) continue;

                        Guid iid = AudioSessionManager2Iid;
                        if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out managerObject) != 0 || managerObject is not IAudioSessionManager2 sessionManager)
                        {
                            continue;
                        }

                        if (sessionManager.GetSessionEnumerator(out sessionEnumerator) != 0 || sessionEnumerator == null)
                        {
                            continue;
                        }

                        if (sessionEnumerator.GetCount(out int sessionCount) != 0 || sessionCount <= 0)
                        {
                            continue;
                        }

                        for (int sessionIndex = 0; sessionIndex < sessionCount; sessionIndex++)
                        {
                            IAudioSessionControl? sessionControl = null;
                            try
                            {
                                if (sessionEnumerator.GetSession(sessionIndex, out sessionControl) != 0 || sessionControl == null)
                                {
                                    continue;
                                }

                                if (sessionControl is not IAudioSessionControl2 sessionControl2)
                                {
                                    continue;
                                }

                                if (sessionControl2.GetProcessId(out uint sessionPid) == 0 &&
                                    sessionPid == (uint)processId &&
                                    sessionControl2.GetState(out int state) == 0 &&
                                    state == AudioSessionStateActive)
                                {
                                    return true;
                                }
                            }
                            finally
                            {
                                if (sessionControl != null)
                                {
                                    Marshal.ReleaseComObject(sessionControl);
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (sessionEnumerator != null)
                        {
                            Marshal.ReleaseComObject(sessionEnumerator);
                        }
                        if (managerObject != null && Marshal.IsComObject(managerObject))
                        {
                            Marshal.ReleaseComObject(managerObject);
                        }
                        if (device != null)
                        {
                            Marshal.ReleaseComObject(device);
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (devices != null)
                {
                    Marshal.ReleaseComObject(devices);
                }
                if (enumerator != null)
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }

            return false;
        }

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject
        {
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection? ppDevices);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);

            [PreserveSig]
            int Item(uint nDevice, out IMMDevice? ppDevice);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate([In] ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        private interface IAudioSessionManager2
        {
            [PreserveSig]
            int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);

            [PreserveSig]
            int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);

            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int sessionCount);

            [PreserveSig]
            int GetSession(int sessionCount, out IAudioSessionControl? session);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
        private interface IAudioSessionControl
        {
            [PreserveSig]
            int GetState(out int pRetVal);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
        private interface IAudioSessionControl2
        {
            [PreserveSig]
            int GetState(out int pRetVal);

            [PreserveSig]
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr eventContext);

            [PreserveSig]
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr eventContext);

            [PreserveSig]
            int GetGroupingParam(out Guid pRetVal);

            [PreserveSig]
            int SetGroupingParam([In] ref Guid @override, IntPtr eventContext);

            [PreserveSig]
            int RegisterAudioSessionNotification(IntPtr newNotifications);

            [PreserveSig]
            int UnregisterAudioSessionNotification(IntPtr newNotifications);

            [PreserveSig]
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int GetProcessId(out uint pRetVal);
        }
    }
}
