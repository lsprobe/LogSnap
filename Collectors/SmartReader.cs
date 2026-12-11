using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ITDiagnosticsTool.Helpers;

namespace ITDiagnosticsTool.Collectors
{
    // Direct SMART / health reader via DeviceIoControl - reads what HD Sentinel reads,
    // bypassing the flaky MSFT_StorageReliabilityCounter WMI class (which returns
    // empty/0 for many consumer NVMe drives, esp. Samsung).
    //   NVMe : IOCTL_STORAGE_QUERY_PROPERTY -> NVMe SMART/Health log page 0x02
    //          (Composite Temperature in Kelvin, Percentage Used = wear, Power On Hours)
    //   SATA : IOCTL_ATA_PASS_THROUGH -> ATA SMART READ DATA (0xB0 / feature 0xD0),
    //          parse attribute table (194/190 temperature; 231/177/173/233/202 SSD wear)
    // Requires a local raw physical-drive handle => local mode + administrator only.
    public class SmartInfo
    {
        public bool HasWear;
        public int  WearPercent;    // percentage used (0 = new)
        public bool HasTemp;
        public int  TempC;
        public bool HasPoh;
        public long PowerOnHours;
        public string Source;
    }

    public static class SmartReader
    {
        // ── Win32 ─────────────────────────────────────────────────────────────
        private const uint GENERIC_READ  = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ  = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const uint IOCTL_ATA_PASS_THROUGH       = 0x0004D02C;

        // STORAGE_PROPERTY_ID / QUERY_TYPE / PROTOCOL_TYPE / NVMe data type
        private const uint StorageDeviceProtocolSpecificProperty = 50;
        private const uint PropertyStandardQuery = 0;
        private const uint ProtocolTypeNvme      = 3;
        private const uint NVMeDataTypeLogPage   = 2;
        private const uint NVMeHealthLogPage     = 0x02;

        private const ushort ATA_FLAGS_DATA_IN = 0x02;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice, uint dwIoControlCode,
            IntPtr lpInBuffer, uint nInBufferSize,
            IntPtr lpOutBuffer, uint nOutBufferSize,
            out uint lpBytesReturned, IntPtr lpOverlapped);

        // ── Public entry ──────────────────────────────────────────────────────
        // preferNvme: from BusType == NVMe. Tries the matching transport first,
        // then the other as a fallback (covers mislabelled bus types).
        public static SmartInfo Read(int driveNumber, bool preferNvme)
        {
            SmartInfo info = preferNvme ? TryNvme(driveNumber) : TryAta(driveNumber);
            if (info != null && (info.HasWear || info.HasTemp)) return info;

            SmartInfo other = preferNvme ? TryAta(driveNumber) : TryNvme(driveNumber);
            if (other != null && (other.HasWear || other.HasTemp)) return other;

            return info != null ? info : other;
        }

        private static SafeFileHandle OpenDrive(int n, uint access)
        {
            return CreateFileW(@"\\.\PhysicalDrive" + n,
                access, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        // ── NVMe : STORAGE_QUERY_PROPERTY -> health log 0x02 ──────────────────
        private static SmartInfo TryNvme(int driveNumber)
        {
            SafeFileHandle h = null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                // IOCTL_STORAGE_QUERY_PROPERTY is FILE_ANY_ACCESS - a zero-access handle
                // works and needs NO administrator. Fall back to read/write if the OS
                // refuses the bare open (rare).
                h = OpenDrive(driveNumber, 0);
                if (h.IsInvalid) { h.Dispose(); h = OpenDrive(driveNumber, GENERIC_READ | GENERIC_WRITE); }
                if (h.IsInvalid) return null;

                const int headerSize = 8;    // STORAGE_PROPERTY_QUERY: PropertyId(4)+QueryType(4)
                const int protoSize  = 40;   // STORAGE_PROTOCOL_SPECIFIC_DATA
                const int logSize    = 512;  // NVMe SMART/Health log
                int total = headerSize + protoSize + logSize;

                buf = Marshal.AllocHGlobal(total);
                for (int i = 0; i < total; i++) Marshal.WriteByte(buf, i, 0);

                // STORAGE_PROPERTY_QUERY
                Marshal.WriteInt32(buf, 0, (int)StorageDeviceProtocolSpecificProperty);
                Marshal.WriteInt32(buf, 4, (int)PropertyStandardQuery);
                // STORAGE_PROTOCOL_SPECIFIC_DATA (at offset 8)
                Marshal.WriteInt32(buf, headerSize + 0,  (int)ProtocolTypeNvme);
                Marshal.WriteInt32(buf, headerSize + 4,  (int)NVMeDataTypeLogPage);
                Marshal.WriteInt32(buf, headerSize + 8,  (int)NVMeHealthLogPage);   // ProtocolDataRequestValue
                Marshal.WriteInt32(buf, headerSize + 12, 0);                        // ProtocolDataRequestSubValue
                Marshal.WriteInt32(buf, headerSize + 16, protoSize);               // ProtocolDataOffset
                Marshal.WriteInt32(buf, headerSize + 20, logSize);                 // ProtocolDataLength

                uint returned;
                bool ok = DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY,
                    buf, (uint)total, buf, (uint)total, out returned, IntPtr.Zero);
                if (!ok)
                {
                    Logger.Log("SmartReader.NVMe drive " + driveNumber + " ioctl err=" + Marshal.GetLastWin32Error());
                    return null;
                }

                int logOff = headerSize + protoSize;   // health log begins here (48)
                int kelvin = Marshal.ReadByte(buf, logOff + 1) | (Marshal.ReadByte(buf, logOff + 2) << 8);
                int used   = Marshal.ReadByte(buf, logOff + 5);

                long poh = 0;   // Power On Hours: 16-byte LE at offset 128, low 8 bytes are plenty
                for (int i = 7; i >= 0; i--)
                    poh = (poh << 8) | (long)Marshal.ReadByte(buf, logOff + 128 + i);

                var info = new SmartInfo();
                info.Source = "NVMe SMART/Health log 0x02 (DeviceIoControl pass-through)";
                if (kelvin > 0) { info.HasTemp = true; info.TempC = kelvin - 273; }
                info.HasWear = true; info.WearPercent = used;   // 0% is a valid reading (new drive)
                if (poh > 0) { info.HasPoh = true; info.PowerOnHours = poh; }
                return info;
            }
            catch (Exception ex)
            {
                Logger.Log("SmartReader.NVMe drive " + driveNumber + ": " + ex.Message);
                return null;
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (h != null && !h.IsInvalid) h.Dispose();
            }
        }

        // ── SATA : ATA_PASS_THROUGH_EX -> SMART READ DATA (0xB0/0xD0) ──────────
        private static SmartInfo TryAta(int driveNumber)
        {
            SafeFileHandle h = null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                // ATA pass-through DOES need read/write access (=> administrator).
                h = OpenDrive(driveNumber, GENERIC_READ | GENERIC_WRITE);
                if (h.IsInvalid) return null;

                // ATA_PASS_THROUGH_EX has two ULONG_PTR fields, so its layout differs
                // between x86 and x64. LogSnap ships x86, but resolve it at runtime.
                bool x64 = IntPtr.Size == 8;
                int offDTL       = 8;                 // DataTransferLength (ULONG)
                int offTimeOut   = x64 ? 16 : 12;     // TimeOutValue     (ULONG_PTR)
                int offDataBufOf = x64 ? 24 : 16;     // DataBufferOffset (ULONG_PTR)
                int offCurTF     = x64 ? 36 : 24;     // CurrentTaskFile[8]
                int headerLen    = x64 ? 56 : 40;     // sizeof(ATA_PASS_THROUGH_EX), aligned
                const int dataLen = 512;
                int total = headerLen + dataLen;

                buf = Marshal.AllocHGlobal(total);
                for (int i = 0; i < total; i++) Marshal.WriteByte(buf, i, 0);

                Marshal.WriteInt16(buf, 0, (short)headerLen);              // Length
                Marshal.WriteInt16(buf, 2, (short)ATA_FLAGS_DATA_IN);      // AtaFlags
                Marshal.WriteInt32(buf, offDTL, dataLen);                  // DataTransferLength
                if (x64)
                {
                    Marshal.WriteInt64(buf, offTimeOut, 10);
                    Marshal.WriteInt64(buf, offDataBufOf, headerLen);
                }
                else
                {
                    Marshal.WriteInt32(buf, offTimeOut, 10);
                    Marshal.WriteInt32(buf, offDataBufOf, headerLen);
                }

                // CurrentTaskFile registers for SMART READ DATA
                Marshal.WriteByte(buf, offCurTF + 0, 0xD0);   // Features  = SMART READ DATA
                Marshal.WriteByte(buf, offCurTF + 1, 0x01);   // SectorCount
                Marshal.WriteByte(buf, offCurTF + 2, 0x00);   // LBA Low
                Marshal.WriteByte(buf, offCurTF + 3, 0x4F);   // LBA Mid  (SMART signature)
                Marshal.WriteByte(buf, offCurTF + 4, 0xC2);   // LBA High (SMART signature)
                Marshal.WriteByte(buf, offCurTF + 5, 0x00);   // Device
                Marshal.WriteByte(buf, offCurTF + 6, 0xB0);   // Command  = SMART

                uint returned;
                bool ok = DeviceIoControl(h, IOCTL_ATA_PASS_THROUGH,
                    buf, (uint)total, buf, (uint)total, out returned, IntPtr.Zero);
                if (!ok)
                {
                    Logger.Log("SmartReader.ATA drive " + driveNumber + " ioctl err=" + Marshal.GetLastWin32Error());
                    return null;
                }

                // SMART attribute table: 2-byte version, then 30 x 12-byte attributes.
                int dataOff = headerLen;
                int tempC = int.MinValue, usedPct = int.MinValue;
                for (int i = 0; i < 30; i++)
                {
                    int a = dataOff + 2 + i * 12;
                    int id = Marshal.ReadByte(buf, a);
                    if (id == 0) continue;
                    int cur    = Marshal.ReadByte(buf, a + 3);   // normalized current value (100 = new)
                    int rawLow = Marshal.ReadByte(buf, a + 5);   // raw byte 0

                    if (id == 194 || id == 190)                  // Temperature / Airflow Temperature
                    {
                        if (tempC == int.MinValue && rawLow > 0 && rawLow < 130) tempC = rawLow;
                    }
                    else if (id == 202)                          // Percent lifetime used (raw = used %)
                    {
                        if (usedPct == int.MinValue && rawLow >= 0 && rawLow <= 100) usedPct = rawLow;
                    }
                    else if (id == 231 || id == 177 || id == 173 || id == 233) // SSD life left (normalized)
                    {
                        if (usedPct == int.MinValue && cur >= 0 && cur <= 100) usedPct = 100 - cur;
                    }
                }

                if (tempC == int.MinValue && usedPct == int.MinValue)
                {
                    Logger.Log("SmartReader.ATA drive " + driveNumber + ": no usable SMART attributes");
                    return null;
                }

                var info = new SmartInfo();
                info.Source = "ATA SMART READ DATA 0xB0 (DeviceIoControl pass-through)";
                if (tempC != int.MinValue)   { info.HasTemp = true; info.TempC = tempC; }
                if (usedPct != int.MinValue) { info.HasWear = true; info.WearPercent = usedPct; }
                return info;
            }
            catch (Exception ex)
            {
                Logger.Log("SmartReader.ATA drive " + driveNumber + ": " + ex.Message);
                return null;
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (h != null && !h.IsInvalid) h.Dispose();
            }
        }
    }
}
