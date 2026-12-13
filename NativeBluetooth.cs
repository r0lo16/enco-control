using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EncoControl
{
    internal static class ErrorText
    {
        public static string Describe(Exception error)
        {
            var socketError = error as SocketException;
            if (socketError != null)
                return "Bluetooth socket error: " + socketError.SocketErrorCode + " (" + socketError.NativeErrorCode + ").";
            var windowsError = error as Win32Exception;
            if (windowsError != null)
                return "Windows Bluetooth error (" + windowsError.NativeErrorCode + ").";
            return error.Message;
        }
    }
    internal sealed class Earbuds
    {
        public string Name;
        public ulong Address;
        public bool Connected; public uint DeviceClass;
        public override string ToString() { return Name + (Connected ? " • connected to Windows" : " • paired"); }
    }

    internal static class Discovery
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Search
        {
            public uint Size;
            public int Authenticated, Remembered, Unknown, Connected, Inquiry;
            public byte Timeout;
            public IntPtr Radio;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct SystemTime
        {
            public ushort Year, Month, Weekday, Day, Hour, Minute, Second, Milliseconds;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct Info
        {
            public uint Size;
            public ulong Address;
            public uint DeviceClass;
            public int Connected, Remembered, Authenticated;
            public SystemTime LastSeen, LastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
        }
        [DllImport("bthprops.cpl", SetLastError = true)]
        static extern IntPtr BluetoothFindFirstDevice(ref Search search, ref Info info);
        [DllImport("bthprops.cpl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool BluetoothFindNextDevice(IntPtr handle, ref Info info);
        [DllImport("bthprops.cpl")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool BluetoothFindDeviceClose(IntPtr handle);

        public static List<Earbuds> Scan()
        {
            var result = new List<Earbuds>();
            var search = new Search { Size = (uint)Marshal.SizeOf(typeof(Search)), Authenticated = 1, Remembered = 1 };
            var info = new Info { Size = (uint)Marshal.SizeOf(typeof(Info)) };
            IntPtr handle = BluetoothFindFirstDevice(ref search, ref info);
            if (handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 259 && error != 0) throw new Win32Exception(error, "Windows Bluetooth error (" + error + ").");
                return result;
            }
            try
            {
                do
                {
                    string name = info.Name ?? "";
                    result.Add(new Earbuds { Name = name, Address = info.Address, Connected = info.Connected != 0, DeviceClass = info.DeviceClass });
                    info.Size = (uint)Marshal.SizeOf(typeof(Info));
                } while (BluetoothFindNextDevice(handle, ref info));
                int error = Marshal.GetLastWin32Error();
                if (error != 259 && error != 0) throw new Win32Exception(error, "Windows Bluetooth error (" + error + ").");
            }
            finally { BluetoothFindDeviceClose(handle); }
            return result.OrderByDescending(d => d.Connected).ToList();
        }
    }

    internal sealed class BluetoothEndpoint : EndPoint
    {
        readonly ulong address;
        readonly Guid service;
        public BluetoothEndpoint(ulong address, Guid service) { this.address = address; this.service = service; }
        public override AddressFamily AddressFamily { get { return (AddressFamily)32; } }
        public override SocketAddress Serialize()
        {
            // SOCKADDR_BTH is packed to one byte; the channel is resolved by Windows from the service UUID.
            var value = new SocketAddress(AddressFamily, 30);
            byte[] addressBytes = BitConverter.GetBytes(address);
            byte[] guidBytes = service.ToByteArray();
            for (int i = 0; i < 8; i++) value[2 + i] = addressBytes[i];
            for (int i = 0; i < 16; i++) value[10 + i] = guidBytes[i];
            return value;
        }
        public override EndPoint Create(SocketAddress value) { return this; }
    }


}

