using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DevProxyApp {
 internal sealed class AutomaticNetworkChangedException:IOException {
  internal AutomaticNetworkChangedException():base("Сеть сменилась. Запустите подбор заново.") {}
 }

 internal static class WindowsNetworkProfile {
  const int Connected = 1;
  static readonly Guid ManagerClass = new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B");

  [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
  interface NetworkManager {
   NetworkEnumerator GetNetworks(int flags);
  }

  [ComImport, Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
  interface NetworkEnumerator {
   [return: MarshalAs(UnmanagedType.IUnknown)]
   object NewEnum();
   [PreserveSig]
   int Next(uint count, out Network network, ref uint fetched);
  }

  [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
  interface Network {
   [return: MarshalAs(UnmanagedType.BStr)]
   string GetName();
   void SetName([MarshalAs(UnmanagedType.BStr)] string name);
   [return: MarshalAs(UnmanagedType.BStr)]
   string GetDescription();
   void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
   Guid GetNetworkId();
  }

  internal static string CurrentKey() {
   NetworkManager manager = null;
   NetworkEnumerator networks = null;
   try {
    manager = (NetworkManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ManagerClass, true));
    networks = manager.GetNetworks(Connected);
    var ids = new List<Guid>();
    while(true) {
     Network network;
     uint fetched = 0;
     int result = networks.Next(1, out network, ref fetched);
     try {
      Marshal.ThrowExceptionForHR(result);
      if(fetched == 0 || network == null)break;
      ids.Add(network.GetNetworkId());
     } finally {if(network != null)Marshal.ReleaseComObject(network);}
    }
    return Key(ids);
   } catch(COMException) {return null;}
   catch(InvalidCastException) {return null;}
   finally {
    if(networks != null)Marshal.ReleaseComObject(networks);
    if(manager != null)Marshal.ReleaseComObject(manager);
   }
  }

  internal static void RequireCurrent(string expected, Func<string> readKey) {
   if(expected!=null&&expected!=readKey())throw new AutomaticNetworkChangedException();
  }

  internal static string Key(IEnumerable<Guid> networks) {
   var ids = networks.Where(id=>id!=Guid.Empty).Distinct().OrderBy(id=>id).Select(id=>id.ToString("N")).ToArray();
   if(ids.Length==0)return null;
   using(var hash = SHA256.Create())
    return Convert.ToBase64String(hash.ComputeHash(Encoding.ASCII.GetBytes(string.Join(",",ids))));
  }
 }
}
