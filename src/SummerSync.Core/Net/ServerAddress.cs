using System;
using System.Globalization;
using System.Net;

namespace SummerSync.Core.Net
{
    public static class ServerAddress
    {
        public static bool TryParse(string address, string port, out IPEndPoint endpoint)
        {
            endpoint = null;
            if (string.IsNullOrEmpty(address)) return false;
            string[] pair = address.Trim().Split(':');
            if (pair.Length > 2) return false;
            if (pair.Length == 2) port = pair[1];
            if (!NetCommand.TryParsePort(port, out int number)) return false;

            // Mono's IPAddress.TryParse also accepts abbreviated and octal addresses.
            string[] octets = pair[0].Split('.');
            if (octets.Length != 4) return false;
            var bytes = new byte[4];
            for (int i = 0; i < bytes.Length; i++)
            {
                if ((octets[i].Length > 1 && octets[i][0] == '0') ||
                    !byte.TryParse(octets[i], NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i]))
                    return false;
            }
            if (bytes[0] == 0 || bytes[0] >= 224) return false;
            endpoint = new IPEndPoint(new IPAddress(bytes), number);
            return true;
        }
    }
}
