using System.Text;

namespace SummerSync.Core.Net
{
    /// <summary>Constants of the wire protocol. Both ends must agree on <see cref="Version"/> to connect.</summary>
    public static class Protocol
    {
        /// <summary>Bumped on any change that makes old and new builds misunderstand each other.</summary>
        public const ushort Version = 43;

        // First byte of every datagram.
        public const byte ConnectRequest = 1;
        public const byte ConnectAccept = 2;
        public const byte ConnectReject = 3;
        public const byte Data = Connection.DataKind;
        public const byte Disconnect = 5;

        // First byte of every message carried inside a data datagram.
        public const byte MessagePlayerList = 1;
        public const byte MessageTimeRequest = 2;
        public const byte MessageTimeResponse = 3;
        public const byte MessageTestReliable = 4;
        public const byte MessageTestUnreliable = 5;
        public const byte MessageRename = 6;

        public const string NamesBuild = "v0.2.43-lake0600";
        public const string RenameBuild = "v0.2.43-lake0400";
        internal static readonly string[] EarlierBuilds = { NamesBuild, "v0.2.43-lake0500", "v0.2.43-lake0400", "v0.2.43-lake0300", "v0.2.43-lake0200" };
        internal static readonly string[] RenameBuilds = { NamesBuild, "v0.2.43-lake0500", RenameBuild };

        /// <summary>
        /// Extracts the leading semantic base version (e.g. "0.2.43" from "v0.2.43-lake0500" or "0.2.43+f36f892a").
        /// Returns empty if the string does not start with a dotted numeric version.
        /// </summary>
        public static string BaseVersion(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return string.Empty;
            int start = (tag[0] == 'v' || tag[0] == 'V') ? 1 : 0;
            int end = start;
            bool hasDot = false;
            bool hasDigit = false;
            while (end < tag.Length)
            {
                char c = tag[end];
                if (c >= '0' && c <= '9')
                {
                    hasDigit = true;
                    end++;
                }
                else if (c == '.')
                {
                    hasDot = true;
                    end++;
                }
                else if (c == '-' || c == '+')
                {
                    break;
                }
                else
                {
                    return string.Empty;
                }
            }

            if (!hasDot || !hasDigit || end <= start || tag[end - 1] == '.') return string.Empty;
            return tag.Substring(start, end - start);
        }

        /// <summary>
        /// Whether two mod version tags share the same SummerSync protocol-43 release line (allowing newer builds
        /// to accept older clients and retry joining older hosts with the host's own tag).
        /// </summary>
        public static bool IsCompatibleModVersion(string localVersion, string remoteVersion)
        {
            if (string.Equals(localVersion, remoteVersion, System.StringComparison.Ordinal)) return true;
            if (string.IsNullOrEmpty(localVersion) || string.IsNullOrEmpty(remoteVersion)) return false;

            string localBase = BaseVersion(localVersion);
            string remoteBase = BaseVersion(remoteVersion);
            if (localBase.Length > 0 && string.Equals(localBase, remoteBase, System.StringComparison.Ordinal))
            {
                return true;
            }

            return localVersion == NamesBuild && System.Array.IndexOf(EarlierBuilds, remoteVersion) >= 0;
        }

        /// <summary>Parses the host's mod version from a standard ModVersionMismatch rejection string.</summary>
        public static bool TryParseHostModVersion(string rejectText, out string hostVersion)
        {
            hostVersion = string.Empty;
            const string prefix = "Host runs SummerSync ";
            if (string.IsNullOrEmpty(rejectText) || !rejectText.StartsWith(prefix, System.StringComparison.Ordinal))
            {
                return false;
            }

            int comma = rejectText.IndexOf(',', prefix.Length);
            if (comma <= prefix.Length)
            {
                return false;
            }

            hostVersion = rejectText.Substring(prefix.Length, comma - prefix.Length).Trim();
            return hostVersion.Length > 0 && hostVersion.Length <= MaxVersionBytes;
        }

        /// <summary>Whether the host build understands Protocol.MessageRename (LakeSync 0.4+).</summary>
        public static bool SupportsRename(string localVersion, string negotiatedBuild)
        {
            if (string.IsNullOrEmpty(negotiatedBuild)) return false;
            if (string.Equals(negotiatedBuild, localVersion, System.StringComparison.Ordinal)) return true;
            if (System.Array.IndexOf(RenameBuilds, negotiatedBuild) >= 0) return true;
            int lake = negotiatedBuild.IndexOf("-lake", System.StringComparison.OrdinalIgnoreCase);
            if (lake >= 0 && lake + 9 <= negotiatedBuild.Length)
            {
                int number;
                if (int.TryParse(negotiatedBuild.Substring(lake + 5, 4), out number))
                {
                    return number >= 400;
                }
            }

            return false;
        }

        public static string DisplayName(string value)
        {
            string name = (value ?? string.Empty).Trim();
            if (name.Length > 24 || Encoding.UTF8.GetByteCount(name) > MaxNameBytes) return string.Empty;
            foreach (char c in name)
            {
                if (!char.IsLetterOrDigit(c) && " ._-'".IndexOf(c) < 0) return string.Empty;
            }
            return name;
        }

        /// <summary>Message types below this belong to the session layer; the game uses this value and above.</summary>
        public const byte FirstUserMessage = 32;

        public const byte HostPlayerId = 0;

        /// <summary>As a send target on the host: every connected client.</summary>
        public const byte Broadcast = 255;

        public const int MaxNameBytes = 64;
        public const int MaxVersionBytes = 64;
        public const int MaxReasonBytes = 200;

        /// <summary>A disconnect notice is unreliable, so it is sent a few times.</summary>
        public const int DisconnectRepeats = 3;

        /// <summary>
        /// Cuts <paramref name="text"/> so that its UTF-8 form fits in <paramref name="maxBytes"/>, without
        /// splitting a character. The receiving end refuses longer strings, so a long player name would
        /// otherwise make its owner unable to connect.
        /// </summary>
        public static string LimitText(string text, int maxBytes)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            char[] chars = text.ToCharArray();
            int length = chars.Length;
            while (length > 0 && (Encoding.UTF8.GetByteCount(chars, 0, length) > maxBytes || char.IsHighSurrogate(chars[length - 1])))
            {
                length--;
            }

            return length == chars.Length ? text : new string(chars, 0, length);
        }
    }

    public enum SessionRole
    {
        None,
        Host,
        Client,
    }

    public enum SessionState
    {
        Idle,
        Connecting,
        Connected,
    }

    public enum DisconnectReason : byte
    {
        None = 0,
        ClosedByUser = 1,
        HostClosed = 2,
        Timeout = 3,
        ConnectFailed = 4,
        ProtocolMismatch = 5,
        ModVersionMismatch = 6,
        GameVersionMismatch = 7,
        ServerFull = 8,
        ProtocolError = 9,
        ReliableOverflow = 10,
    }
}
