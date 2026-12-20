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
    public class AppTarget

    {

        public string Id { get; set; }

        public string DisplayName { get; set; }

        public string ExePath { get; set; }

        public string ConfigPath { get; set; }

        public bool IsCustom { get; set; }

        public bool IsInstalled

        {

            get { return !string.IsNullOrEmpty(ExePath) && File.Exists(ExePath); }

        }

        public override string ToString()

        {

            string status = IsInstalled ? "[Установлено]" : "[Не найдено]";

            return string.Format("{0}  —  {1}", DisplayName, status);

        }

    }

    public class ProxyProfileItem

    {

        public string Name { get; set; }

        public string Url { get; set; }

        public string ColorTag { get; set; }

        public bool Favorite { get; set; }

        public string DnsHost { get; set; }

        public override string ToString()

        {

            return string.Format("{0} ({1})", Name, Url);

        }

    }
}
