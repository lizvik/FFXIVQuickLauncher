using Serilog;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.Intrinsics.X86;
using System.Management;

namespace XIVLauncher.Common
{
    internal class SdoUtils
    {
        private static Lazy<string> deviceId = new(() => string.Join(":", GetMacAddress(), GetCPUId(), GetDiskSerialNumber()));

        public static string GetDeviceId()
        {
            return deviceId.Value;
        }

        public static string GetMD5(byte[] payload)
        {
            using var check = MD5.Create();
            var md5Bytes = check.ComputeHash(payload);
            return BitConverter.ToString(md5Bytes).Replace("-", string.Empty).ToUpper();
        }

        private static string GetCPUId()
        {
            var result = String.Empty;
            try
            {
                var cpuinfoBuffer = new byte[0x30];
                for (var i = 0; i < 3; i++)
                {
                    var (eax, ebx, ecx, edx) = X86Base.CpuId(unchecked((int)0x80000002) + i, 0);
                    BitConverter.GetBytes(eax).CopyTo(cpuinfoBuffer, 16 * i);
                    BitConverter.GetBytes(ebx).CopyTo(cpuinfoBuffer, 16 * i + 4);
                    BitConverter.GetBytes(ecx).CopyTo(cpuinfoBuffer, 16 * i + 8);
                    BitConverter.GetBytes(edx).CopyTo(cpuinfoBuffer, 16 * i + 12);
                }
                var validLength = cpuinfoBuffer.Length;
                while (cpuinfoBuffer[validLength - 1] == '\0' && validLength > 1)
                {
                    validLength--;
                }
                return GetMD5(cpuinfoBuffer.Take(validLength).ToArray());
            }
            catch
            {
                Log.Error("Failed to get CPU ID");
            }
            return result;
        }

        public static string GetMacAddress()
        {
            var result = String.Empty;
            try
            {
                var macAddress = WINGetAdaptersInfo.GetAdapters();
                return GetMD5(ASCIIEncoding.ASCII.GetBytes(macAddress));
            }
            catch
            {
                Log.Error("Failed to get MacAddress");
            }
            return result;
        }

        public static string GetMac()
        {
            var result = String.Empty;
            try
            {
                return  WINGetAdaptersInfo.GetAdapters();
            }
            catch
            {
                Log.Error("Failed to get MacAddress");
            }
            return result;
        }

        private static string GetDiskSerialNumber()
        {
            var result = String.Empty;
            try
            {
                using ManagementObjectSearcher getPartitionsOnDisk = new
                    ManagementObjectSearcher("select * from Win32_DiskDrive");

                string hardDiskID = "";
                foreach (ManagementObject mo in getPartitionsOnDisk.Get())
                {
                    if (mo["Index"]?.ToString() != "0") continue;
                    hardDiskID = mo["SerialNumber"]?.ToString() ?? "";
                    break;
                }
                result = GetMD5(ASCIIEncoding.ASCII.GetBytes(hardDiskID));
            }
            catch
            {
                Log.Error("Failed to get DiskSerialNumber");
            }
            return result;
        }
    }

    internal class WINGetAdaptersInfo
    {
        [DllImport("iphlpapi.dll")]
        private static extern int GetAdaptersInfo(IntPtr pAdapterInfo, ref Int64 pBufOutLen);

        [StructLayout(LayoutKind.Sequential)]
        private struct IP_ADDRESS_STRING
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
            public string Address;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IP_ADDR_STRING
        {
            public IntPtr Next;
            public IP_ADDRESS_STRING IpAddress;
            public IP_ADDRESS_STRING IpMask;
            public Int32 Context;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IP_ADAPTER_INFO
        {
            public IntPtr Next;
            public Int32 ComboIndex;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256 + 4)]
            public string AdapterName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128 + 4)]
            public string AdapterDescription;
            public UInt32 AddressLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public byte[] Address;
            public Int32 Index;
            public UInt32 Type;
            public UInt32 DhcpEnabled;
            public IntPtr CurrentIpAddress;
            public IP_ADDR_STRING IpAddressList;
            public IP_ADDR_STRING GatewayList;
            public IP_ADDR_STRING DhcpServer;
            public bool HaveWins;
            public IP_ADDR_STRING PrimaryWinsServer;
            public IP_ADDR_STRING SecondaryWinsServer;
            public Int32 LeaseObtained;
            public Int32 LeaseExpires;
        }

        public static string GetAdapters()
        {
            long structSize = Marshal.SizeOf(typeof(IP_ADAPTER_INFO));
            IntPtr pArray = Marshal.AllocHGlobal((int)new IntPtr(structSize));
            var macAddress = string.Empty;
            int ret = GetAdaptersInfo(pArray, ref structSize);
            if (ret == 111) // ERROR_BUFFER_OVERFLOW == 111
            {
                pArray = Marshal.ReAllocHGlobal(pArray, new IntPtr(structSize));
                ret = GetAdaptersInfo(pArray, ref structSize);
            } // if

            if (ret == 0)
            {
                // Call Succeeded
                var entry = Marshal.PtrToStructure<IP_ADAPTER_INFO>(pArray);
                var mac = new string[entry.AddressLength];
                for (int i = 0; i < entry.AddressLength; i++)
                {
                    mac[i] = $"{entry.Address[i]:X2}";
                }
                macAddress = string.Join("-", mac);
                Marshal.FreeHGlobal(pArray);
            } // if
            else
            {
                Marshal.FreeHGlobal(pArray);
                throw new InvalidOperationException("GetAdaptersInfo failed: " + ret);
            }
            return macAddress;
        } // GetAdapters
    }
}
