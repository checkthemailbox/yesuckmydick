using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace SummerSync.Core.Net
{
    /// <summary>A direct-connect target as typed by a player. Domains stay as names until they are resolved.</summary>
    public sealed class ServerEndpoint
    {
        public ServerEndpoint(string host, int port, IPAddress literal)
        {
            Host = host;
            Port = port;
            Literal = literal;
        }

        /// <summary>The canonical host name or IPv4 text, without a port.</summary>
        public string Host { get; private set; }

        public int Port { get; private set; }

        /// <summary>The typed IPv4 address, or null when <see cref="Host"/> is a domain name.</summary>
        public IPAddress Literal { get; private set; }

        public bool IsLiteral
        {
            get { return Literal != null; }
        }

        public override string ToString()
        {
            return Host + ":" + Port.ToString(CultureInfo.InvariantCulture);
        }

        public override bool Equals(object other)
        {
            var endpoint = other as ServerEndpoint;
            return endpoint != null && endpoint.Port == Port && string.Equals(endpoint.Host, Host, StringComparison.OrdinalIgnoreCase);
        }

        public override int GetHashCode()
        {
            return Port ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Host);
        }
    }

    public static class ServerAddress
    {
        /// <summary>
        /// Parses a separate host and port, or a single "host:port" text. IPv4 has to be exact; a domain follows
        /// ordinary ASCII DNS host-name rules. IPv6 is rejected because the peer-id wire format is IPv4-only.
        /// </summary>
        public static bool TryParse(string address, string port, out ServerEndpoint endpoint)
        {
            endpoint = null;
            if (address == null) return false;
            string text = address.Trim();
            if (text.Length == 0) return false;

            int separator = text.IndexOf(':');
            if (separator != text.LastIndexOf(':')) return false;
            string host = separator < 0 ? text : text.Substring(0, separator).Trim();
            if (separator >= 0) port = text.Substring(separator + 1).Trim();
            else if (port != null) port = port.Trim();
            if (host.Length == 0 || !NetCommand.TryParsePort(port, out int number)) return false;

            IPAddress literal;
            if (TryParseIPv4(host, out literal))
            {
                endpoint = new ServerEndpoint(literal.ToString(), number, literal);
                return true;
            }

            string domain = CanonicalHostName(host);
            if (domain == null) return false;
            endpoint = new ServerEndpoint(domain, number, null);
            return true;
        }

        /// <summary>Resolves a parsed endpoint to the first IPv4 address DNS returns for it.</summary>
        public static bool TryResolveIPv4(ServerEndpoint endpoint, out IPAddress address, out string error)
        {
            if (endpoint == null) throw new ArgumentNullException("endpoint");
            if (endpoint.IsLiteral)
            {
                address = endpoint.Literal;
                error = null;
                return true;
            }

            address = null;
            try
            {
                IPAddress[] answers = Dns.GetHostAddresses(endpoint.Host);
                for (int i = 0; i < answers.Length; i++)
                {
                    if (answers[i].AddressFamily == AddressFamily.InterNetwork &&
                        TryParseIPv4(answers[i].ToString(), out address))
                    {
                        error = null;
                        return true;
                    }
                }

                error = endpoint.Host + " has no IPv4 address.";
            }
            catch (Exception exception)
            {
                error = endpoint.Host + " could not be resolved: " + exception.Message;
            }

            return false;
        }

        /// <summary>Strict dotted-quad parsing: Mono also accepts abbreviated and octal-looking addresses.</summary>
        public static bool TryParseIPv4(string text, out IPAddress address)
        {
            address = null;
            if (text == null) return false;
            string[] octets = text.Split('.');
            if (octets.Length != 4) return false;
            var bytes = new byte[4];
            for (int i = 0; i < bytes.Length; i++)
            {
                if ((octets[i].Length > 1 && octets[i][0] == '0') ||
                    !byte.TryParse(octets[i], NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i]))
                    return false;
            }
            if (bytes[0] == 0 || bytes[0] >= 224) return false;
            address = new IPAddress(bytes);
            return true;
        }

        /// <summary>The canonical lower-case ASCII host name, or null when it is not a valid DNS name.</summary>
        public static string CanonicalHostName(string text)
        {
            if (text == null) return null;
            string host = text.Trim();
            if (host.EndsWith(".", StringComparison.Ordinal)) host = host.Substring(0, host.Length - 1);
            if (host.Length == 0 || host.Length > 253) return null;

            if (IPAddress.TryParse(host, out _)) return null;
            bool hasLetter = false;
            string[] labels = host.Split('.');
            for (int i = 0; i < labels.Length; i++)
            {
                string label = labels[i];
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length - 1] == '-') return null;
                for (int j = 0; j < label.Length; j++)
                {
                    char c = label[j];
                    if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                    {
                        hasLetter = true;
                    }
                    else if (!(c >= '0' && c <= '9') && c != '-')
                    {
                        return null;
                    }
                }
            }

            // A digit-only name is ambiguous with malformed IPv4 and cannot be a public host name anyway.
            return hasLetter ? host.ToLowerInvariant() : null;
        }
    }
}
