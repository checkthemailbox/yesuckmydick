using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Ui;
using SummerSync.Unity.Ui;
using UnityEngine;
using Kit = SummerSync.Unity.Ui.Ui;

namespace SummerSync.Unity.Menu
{
    internal sealed partial class WorldWindow
    {
        private const int ServerLimit = 5;
        private readonly List<string> servers = new List<string>();
        private int directPort;
        private string address = "";
        private string port = "27842";
        private string joining;
        private string serverFile;

        public void OpenServers()
        {
            if (network.Manager.IsActive) return;
            mode = Mode.Servers;
            Hush();
            if (serverFile != null || string.IsNullOrEmpty(ModRuntime.SettingsFolder)) return;
            serverFile = Path.Combine(ModRuntime.SettingsFolder, "servers.txt");
            try
            {
                if (!File.Exists(serverFile)) return;
                foreach (string entry in File.ReadAllLines(serverFile))
                {
                    if (ServerAddress.TryParse(entry, null, out ServerEndpoint endpoint) && !servers.Contains(endpoint.ToString()))
                        servers.Add(endpoint.ToString());
                    if (servers.Count == ServerLimit) break;
                }
            }
            catch (Exception e)
            {
                log.Warning(LogCategory.Net, "Cannot load saved servers: " + e.Message);
                serverFile = null;
            }
        }

        private void StoreServers(string entry, bool remove)
        {
            servers.Remove(entry);
            if (!remove) servers.Insert(0, entry);
            if (servers.Count > ServerLimit) servers.RemoveAt(ServerLimit);
            try
            {
                if (serverFile != null) File.WriteAllLines(serverFile, servers.ToArray());
            }
            catch (Exception e)
            {
                log.Warning(LogCategory.Net, "Cannot save servers: " + e.Message);
                serverFile = null;
            }
        }

        private void ConnectTo(string input, bool saveOnly)
        {
            if (network.Manager.IsActive || network.ResolvingJoin || joining != null) return;
            if (!ServerAddress.TryParse(input, port, out ServerEndpoint endpoint))
            {
                Say("Enter an IPv4 address or domain and port 1-65535.", "Ingresá una IP o dominio y un puerto del 1 al 65535.", true);
                return;
            }
            Hush();
            address = endpoint.Host;
            port = endpoint.Port.ToString(CultureInfo.InvariantCulture);
            if (saveOnly)
            {
                StoreServers(endpoint.ToString(), false);
                return;
            }

            network.JoinUdp(endpoint.Host, endpoint.Port);
            if (network.Manager.Mode == NetworkMode.Client || network.ResolvingJoin) joining = endpoint.ToString();
            else Say("Could not start the connection. Check F12.", "No se pudo conectar. Revisá F12.", true);
        }

        private void UpdateJoin()
        {
            if (joining == null)
            {
                if (network.Manager.IsActive) Close();
                return;
            }
            if (network.ResolvingJoin) return;
            if (network.Manager.Mode != NetworkMode.Client || network.Manager.TransportName != Net.NetworkController.UdpTransportName)
            {
                joining = null;
                Say("Join failed: " + network.LastDisconnect, "Falló la conexión: " + network.LastDisconnect, true);
            }
            else if (network.Manager.Session.State == SessionState.Connected)
            {
                StoreServers(joining, false);
                joining = null;
                Close();
            }
        }

        private void CancelJoin()
        {
            if (joining == null) return;
            joining = null;
            network.CancelJoin();
        }

        private void DrawServers()
        {
            float gap = Kit.U(10);
            float row = Kit.RowOf(UiRole.Button) + gap;
            float width = Mathf.Min(Screen.width - gap * 2, Kit.U(880));
            float height = Kit.RowOf(UiRole.Title) + Kit.U(36) + 11 * row + 9 * gap;
            Rect body = Kit.Window(new Rect((Screen.width - width) / 2, (Screen.height - height) / 2, width, height),
                Kit.Of(Texts.Pick("Servers", "Servidores")), Kit.Of("LakeSync 0.5"));
            Event key = Event.current;
            bool busy = joining != null;
            if (key.type == EventType.KeyDown && key.keyCode == KeyCode.Escape)
            {
                key.Use();
                if (busy) CancelJoin();
                else Close();
                return;
            }
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !busy;
            float action = Mathf.Round(body.width * .18f);
            float right = body.xMax - action;
            float middle = right - gap - action;
            float portX = middle - gap - Kit.U(132);
            float y = body.y;
            Kit.Heading(new Rect(body.x, y, portX - gap - body.x, row), Kit.Of(Texts.Pick("Host or domain", "IP o dominio")));
            Kit.Heading(new Rect(portX, y, Kit.U(132), row), Kit.Of(Texts.Pick("UDP port", "Puerto UDP")));
            y += row;
            GUI.SetNextControlName("LakeAddress");
            string typed = Kit.Field(new Rect(body.x, y, portX - gap - body.x, row), address, 260);
            GUI.SetNextControlName("LakePort");
            string typedPort = Kit.Field(new Rect(portX, y, Kit.U(132), row), port, 8);
            if (typed != address || typedPort != port)
            {
                Hush();
                if (typed.Length > address.Length + 1 && typed.Contains(":") && ServerAddress.TryParse(typed, null, out ServerEndpoint pasted))
                {
                    typed = pasted.Host;
                    typedPort = pasted.Port.ToString(CultureInfo.InvariantCulture);
                }
                address = typed;
                port = typedPort;
            }
            if (!busy && key.type == EventType.KeyDown && key.keyCode == KeyCode.Tab)
            {
                GUI.FocusControl(GUI.GetNameOfFocusedControl() == "LakeAddress" ? "LakePort" : "LakeAddress");
                key.Use();
            }
            if (Kit.Button(new Rect(middle, y, action, row), Texts.Pick("Save", "Guardar"))) ConnectTo(address, true);
            if (Kit.Button(new Rect(right, y, action, row), Texts.Pick("Join", "Entrar"), true, UiButton.Main) ||
                (!busy && key.type == EventType.KeyDown && (key.keyCode == KeyCode.Return || key.keyCode == KeyCode.KeypadEnter)))
            {
                key.Use();
                ConnectTo(address, false);
            }
            y += row + gap;
            string status = joining != null
                ? (network.ResolvingJoin ? Texts.Pick("Resolving ", "Resolviendo ") : Texts.Pick("Connecting to ", "Conectando a ")) + joining
                : Message ?? Texts.Pick("Enter an IP or domain, or paste play.example.com:27842.",
                    "Ingresá una IP o dominio, o pegá play.example.com:27842.");
            Kit.Cell(new Rect(body.x, y, body.width, row), Kit.Of(status), Message == null ? UiColors.Muted : UiColors.Warning);
            y += row + gap;
            Kit.Heading(new Rect(body.x, y, body.width, row), Kit.Of(serverFile == null
                ? Texts.Pick("This session only", "Solo esta sesión") : Texts.Pick("Saved servers", "Servidores guardados")));
            y += row + gap;
            if (servers.Count == 0)
                Kit.Body(new Rect(body.x, y, body.width, row), Kit.Of(Texts.Pick("Your last five connections appear here.",
                    "Acá aparecen tus últimas cinco conexiones.")), UiColors.Muted);
            for (int i = 0; i < servers.Count; i++)
            {
                float top = y + i * (row + gap);
                string entry = servers[i];
                Kit.Table(new Rect(body.x, top, middle - body.x - gap, row));
                Kit.Cell(new Rect(body.x + gap, top, middle - body.x - 2 * gap, row), Kit.Of(entry), UiColors.White);
                if (Kit.Button(new Rect(middle, top, action, row), Texts.Pick("Forget", "Quitar")))
                {
                    StoreServers(entry, true);
                    break;
                }
                if (Kit.Button(new Rect(right, top, action, row), Texts.Pick("Join", "Entrar"))) ConnectTo(entry, false);
            }
            y = body.yMax - row;
            Kit.Cell(new Rect(body.x, y - row - gap, body.width, row), Kit.Of(Texts.Pick(
                "Hosting shares your save. Use a trusted LAN or VPN.",
                "Compartís tu partida al hostear. Usá una LAN de confianza o VPN.")), UiColors.Muted);
            if (Kit.Button(new Rect(body.x, y, body.width * .58f, row), Texts.Pick("Host on this port", "Hostear en este puerto")))
            {
                if (address.Contains(":"))
                {
                    Say("For hosting, enter the port separately.", "Para hostear, ingresá el puerto por separado.", true);
                }
                else if (NetCommand.TryParsePort(port, out int number))
                {
                    OpenHost();
                    directPort = number;
                }
                else Say("Use a UDP port from 1 to 65535.", "Usá un puerto UDP del 1 al 65535.", true);
            }
            GUI.enabled = enabled;
            if (Kit.Button(new Rect(body.xMax - body.width * .38f, y, body.width * .38f, row),
                busy ? Texts.Pick("Cancel join", "Cancelar") : Texts.Pick("Close", "Cerrar")))
            {
                if (busy) CancelJoin();
                else Close();
            }
            GUI.Button(new Rect(0, 0, Screen.width, Screen.height), GUIContent.none, UiSkin.Bare);
        }
    }
}
