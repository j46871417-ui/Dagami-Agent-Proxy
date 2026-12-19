using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DevProxyApp
{
    public static class DnsManager

    {

        public const string PrimaryDns = "185.149.145.6";

        public const string SecondaryDns = "1.1.1.1";

        public const string DnsHost = "dns.dagami.ru";

        public static bool IsAdministrator()

        {

            try

            {

                using (var identity = WindowsIdentity.GetCurrent())

                {

                    var principal = new WindowsPrincipal(identity);

                    return principal.IsInRole(WindowsBuiltInRole.Administrator);

                }

            }

            catch { return false; }

        }

        static bool RunElevatedScript(string psCommands, string successDesc, out string msg)

        {

            string tempFile = Path.Combine(Path.GetTempPath(), "devproxy_dns_" + Guid.NewGuid().ToString("N") + ".ps1");

            string resultFile = Path.Combine(Path.GetTempPath(), "devproxy_dns_" + Guid.NewGuid().ToString("N") + ".txt");

            try

            {

                string fullScript =

                    "$adapterNames = ''\r\n" +

                    "try {\r\n" +

                    psCommands + "\r\n" +

                    "[System.IO.File]::WriteAllText('" + resultFile.Replace("\\", "\\\\") + "', ('OK:' + $adapterNames), [System.Text.Encoding]::UTF8)\r\n" +

                    "exit 0\r\n" +

                    "} catch {\r\n" +

                    "[System.IO.File]::WriteAllText('" + resultFile.Replace("\\", "\\\\") + "', ('ERR:' + $_.Exception.Message), [System.Text.Encoding]::UTF8)\r\n" +

                    "exit 1\r\n" +

                    "}";

                File.WriteAllText(tempFile, fullScript, Encoding.UTF8);

                ProcessStartInfo psi = new ProcessStartInfo();

                psi.FileName = "powershell.exe";

                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + tempFile + "\"";

                if (IsAdministrator())

                {

                    psi.UseShellExecute = false;

                    psi.CreateNoWindow = true;

                }

                else

                {

                    psi.Verb = "runas";

                    psi.UseShellExecute = true;

                    psi.WindowStyle = ProcessWindowStyle.Hidden;

                }

                using (var p = Process.Start(psi))

                {

                    if (p != null)

                    {

                        p.WaitForExit(15000);

                    }

                }

                if (File.Exists(resultFile))

                {

                    string output = File.ReadAllText(resultFile, Encoding.UTF8).Trim();

                    if (output.StartsWith("OK:"))

                    {

                        string adapters = output.Substring(3).Trim();

                        msg = successDesc + (!string.IsNullOrEmpty(adapters) ? " для: " + adapters : "");

                        return true;

                    }

                    if (output.StartsWith("ERR:"))

                    {

                        msg = "Ошибка настройки DNS: " + output.Substring(4);

                        return false;

                    }

                }

                msg = successDesc;

                return true;

            }

            catch (System.ComponentModel.Win32Exception wEx)

            {

                if (wEx.NativeErrorCode == 1223) // ERROR_CANCELLED (user clicked "No" on UAC)

                {

                    msg = "Настройка DNS отменена пользователем (отклонен запрос прав администратора).";

                    return false;

                }

                msg = "Ошибка вызова UAC: " + wEx.Message;

                return false;

            }

            catch (Exception ex)

            {

                msg = "Ошибка при установке DNS: " + ex.Message;

                return false;

            }

            finally

            {

                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }

                try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }

            }

        }

        public static bool ApplyDagamiDns(out string msg)

        {

            string commands = string.Format(

                "$adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {{ $_.Status -eq 'Up' -and $_.InterfaceDescription -notlike '*Virtual*' -and $_.InterfaceDescription -notlike '*VMware*' }};\r\n" +

                "if (-not $adapters) {{ $adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {{ $_.Status -eq 'Up' }} }};\r\n" +

                "foreach ($a in $adapters) {{\r\n" +

                "    Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ResetServerAddresses -ErrorAction SilentlyContinue;\r\n" +

                "    Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ServerAddresses ('{0}', '{1}') -ErrorAction SilentlyContinue\r\n" +

                "}};\r\n" +

                "Clear-DnsClientCache -ErrorAction SilentlyContinue;\r\n" +

                "$adapterNames = ($adapters | Select-Object -ExpandProperty Name) -join ', '",

                PrimaryDns, SecondaryDns

            );

            return RunElevatedScript(commands, "DNS dagami (" + PrimaryDns + ") установлен", out msg);

        }

        public static bool RestoreDns(out string msg)

        {

            string commands =

                "$adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' };\r\n" +

                "foreach ($a in $adapters) {\r\n" +

                "    Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ResetServerAddresses -ErrorAction SilentlyContinue\r\n" +

                "};\r\n" +

                "Clear-DnsClientCache -ErrorAction SilentlyContinue;\r\n" +

                "$adapterNames = ($adapters | Select-Object -ExpandProperty Name) -join ', '";

            return RunElevatedScript(commands, "DNS успешно сброшен на DHCP (автоматический)", out msg);

        }

        public static bool TestDnsServer(out string msg)

        {

            try

            {

                var t0 = DateTime.Now;

                using (var client = new UdpClient())

                {

                    client.Client.ReceiveTimeout = 2500;

                    client.Client.SendTimeout = 2500;

                    client.Connect(PrimaryDns, 53);

                    // Standard DNS query packet for google.com

                    byte[] query = new byte[] {

                        0xAA, 0xBB, // ID

                        0x01, 0x00, // Recursion desired

                        0x00, 0x01, // QDCOUNT: 1

                        0x00, 0x00, // ANCOUNT: 0

                        0x00, 0x00, // NSCOUNT: 0

                        0x00, 0x00, // ARCOUNT: 0

                        // 6 google 3 com 0

                        0x06, 0x67, 0x6F, 0x6F, 0x67, 0x6C, 0x65,

                        0x03, 0x63, 0x6F, 0x6D,

                        0x00,

                        0x00, 0x01, // Type A

                        0x00, 0x01  // Class IN

                    };

                    client.Send(query, query.Length);

                    IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);

                    byte[] resp = client.Receive(ref ep);

                    double ms = (DateTime.Now - t0).TotalMilliseconds;

                    if (resp != null && resp.Length > 12)

                    {

                        msg = string.Format("DNS dagami ({0}:53) доступен! Задержка: {1:F0} мс.", PrimaryDns, ms);

                        return true;

                    }

                }

                msg = "DNS dagami (" + PrimaryDns + ") не ответил вовремя.";

                return false;

            }

            catch (Exception ex)

            {

                msg = "Ошибка проверки DNS: " + ex.Message;

                return false;

            }

        }

    }
}
