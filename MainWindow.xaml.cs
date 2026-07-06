using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Net_Toolkit
{
    public partial class MainWindow : Window
    {
        #region Fields

        private Dictionary<string, (string primary, string secondary)> dnsServers;
        private List<NetworkInterface> networkAdapters;
        private TextBox[] primaryOctets;
        private TextBox[] secondaryOctets;

        private bool isPrimaryPingRunning = false;
        private bool isSecondaryPingRunning = false;
        private bool isUpdatingFromCombo = false;
        private string selectedAdapter = "All Adapters";

        // Store original DNS for comparison / cancel support
        private string originalPrimaryDns = "";
        private string originalSecondaryDns = "";
        private string originalAdapter = "All Adapters";
        private string originalDnsProvider = "";

        // Activity log shown on the Network Tools tab, newest entry first
        private ObservableCollection<string> toolLog;

        #endregion

        #region Initialization

        public MainWindow()
        {
            InitializeComponent();

            primaryOctets = new[] { PrimaryOctet1, PrimaryOctet2, PrimaryOctet3, PrimaryOctet4 };
            secondaryOctets = new[] { SecondaryOctet1, SecondaryOctet2, SecondaryOctet3, SecondaryOctet4 };
            SetupOctetGroup(primaryOctets, isPrimary: true);
            SetupOctetGroup(secondaryOctets, isPrimary: false);

            InitializeDnsServers();
            LoadNetworkAdapters();
            LoadCurrentDnsSettings();
            DisableCancelButton();

            toolLog = new ObservableCollection<string> { "Nothing run yet." };
            ToolLogList.ItemsSource = toolLog;
        }

        private void InitializeDnsServers()
        {
            dnsServers = new Dictionary<string, (string, string)>
            {
                { "Default DNS", ("", "") },
                { "Custom", ("", "") },
                { "Google Public DNS", ("8.8.8.8", "8.8.4.4") },
                { "Cloudflare DNS", ("1.1.1.1", "1.0.0.1") },
                { "Cloudflare Malware Blocking", ("1.1.1.2", "1.0.0.2") },
                { "Cloudflare Family Shield", ("1.1.1.3", "1.0.0.3") },
                { "Quad9 DNS", ("9.9.9.9", "149.112.112.112") },
                { "Quad9 (No Malware Blocking)", ("9.9.9.10", "149.112.112.10") },
                { "OpenDNS Home", ("208.67.222.222", "208.67.220.220") },
                { "OpenDNS Family Shield", ("208.67.222.123", "208.67.220.123") },
                { "Verisign DNS", ("64.6.64.6", "64.6.65.6") },
                { "Comodo Secure DNS", ("8.26.56.26", "8.20.247.20") },
                { "AdGuard DNS", ("94.140.14.14", "94.140.15.15") },
                { "AdGuard Family Protection", ("94.140.14.15", "94.140.15.16") },
                { "CleanBrowsing Family", ("185.228.168.168", "185.228.169.168") },
                { "CleanBrowsing Adult", ("185.228.168.10", "185.228.169.11") },
                { "Alternate DNS", ("76.76.19.19", "76.223.122.150") },
                { "Level3 DNS", ("209.244.0.3", "209.244.0.4") },
                { "Yandex.DNS", ("77.88.8.8", "77.88.8.1") },
                { "DNS.WATCH", ("84.200.69.80", "84.200.70.40") },
                { "Neustar UltraDNS", ("64.6.64.6", "64.6.65.6") }
            };

            foreach (var server in dnsServers.Keys)
            {
                DnsServerComboBox.Items.Add(server);
            }

            DnsServerComboBox.SelectedIndex = 0;
        }

        #endregion

        #region Network Adapter Handling

        private void LoadNetworkAdapters()
        {
            RefreshNetworkAdapters(resetSelection: true);
        }

        private void SelectNetworkAdapter_DropDownOpened(object sender, EventArgs e)
        {
            // Re-detect adapters every time the dropdown opens so newly connected
            // or disconnected adapters are reflected without restarting the app.
            RefreshNetworkAdapters(resetSelection: false);
        }

        private void RefreshNetworkAdapters(bool resetSelection)
        {
            string previouslySelectedName = resetSelection ? null : selectedAdapter;

            networkAdapters = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                             ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .OrderByDescending(ni => ni.OperationalStatus == OperationalStatus.Up)
                .ThenBy(ni => ni.Name)
                .ToList();

            SelectNetworkAdapter.Items.Clear();
            SelectNetworkAdapter.Items.Add(new ComboBoxItem { Content = "All Adapters", Tag = "All Adapters" });

            foreach (var adapter in networkAdapters)
            {
                string status = adapter.OperationalStatus == OperationalStatus.Up ? "Connected" : "Disconnected";
                SelectNetworkAdapter.Items.Add(new ComboBoxItem
                {
                    Content = $"{adapter.Name} ({status})",
                    Tag = adapter.Name
                });
            }

            if (!resetSelection && previouslySelectedName != null && SelectAdapterByName(previouslySelectedName))
            {
                return;
            }

            SelectNetworkAdapter.SelectedIndex = 0;
            selectedAdapter = "All Adapters";
            if (resetSelection) originalAdapter = "All Adapters";
        }

        private bool SelectAdapterByName(string name)
        {
            foreach (ComboBoxItem item in SelectNetworkAdapter.Items)
            {
                if ((string)item.Tag == name)
                {
                    SelectNetworkAdapter.SelectedItem = item;
                    return true;
                }
            }
            return false;
        }

        private void AdapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SelectNetworkAdapter.SelectedItem is ComboBoxItem item)
            {
                selectedAdapter = (string)item.Tag;
                CheckIfChanged();
            }
        }

        #endregion

        #region DNS Settings Load & Provider Matching

        private void LoadCurrentDnsSettings()
        {
            try
            {
                var activeInterface = networkAdapters.FirstOrDefault(a => a.OperationalStatus == OperationalStatus.Up)
                                       ?? networkAdapters.FirstOrDefault();

                if (activeInterface != null)
                {
                    var ipProperties = activeInterface.GetIPProperties();
                    var dnsAddresses = ipProperties.DnsAddresses.Select(ip => ip.ToString()).ToList();

                    isUpdatingFromCombo = true;

                    if (dnsAddresses.Count > 0)
                    {
                        originalPrimaryDns = dnsAddresses[0];
                        SetIp(primaryOctets, dnsAddresses[0]);
                    }
                    if (dnsAddresses.Count > 1)
                    {
                        originalSecondaryDns = dnsAddresses[1];
                        SetIp(secondaryOctets, dnsAddresses[1]);
                    }

                    isUpdatingFromCombo = false;

                    // Remember the system's own DNS so "Default DNS" can offer it as a selectable option
                    dnsServers["Default DNS"] = (dnsAddresses.ElementAtOrDefault(0) ?? "", dnsAddresses.ElementAtOrDefault(1) ?? "");

                    // Auto-detect and match DNS to ComboBox
                    MatchDnsToComboBox(dnsAddresses);

                    // SetIp()/MatchDnsToComboBox() both run with isUpdatingFromCombo=true and never ping,
                    // so kick off the initial resolve-time check for the detected DNS here.
                    if (dnsAddresses.Count > 0 && IsValidIpAddress(dnsAddresses[0]))
                        PerformPingTest(dnsAddresses[0], true);

                    if (dnsAddresses.Count > 1 && IsValidIpAddress(dnsAddresses[1]))
                        PerformPingTest(dnsAddresses[1], false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error loading DNS settings: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void MatchDnsToComboBox(List<string> currentDnsAddresses)
        {
            isUpdatingFromCombo = true;

            // Check each known provider (Default DNS is handled separately as the fallback) to see if it matches current DNS
            foreach (var dnsProvider in dnsServers)
            {
                if (dnsProvider.Key == "Default DNS") continue;

                bool fullMatch = dnsProvider.Value.primary == currentDnsAddresses.ElementAtOrDefault(0) &&
                                  dnsProvider.Value.secondary == currentDnsAddresses.ElementAtOrDefault(1);

                bool primaryOnlyMatch = dnsProvider.Value.primary == currentDnsAddresses.ElementAtOrDefault(0) &&
                                         string.IsNullOrEmpty(dnsProvider.Value.secondary);

                if (fullMatch || primaryOnlyMatch)
                {
                    DnsServerComboBox.SelectedItem = dnsProvider.Key;
                    originalDnsProvider = dnsProvider.Key;
                    isUpdatingFromCombo = false;
                    return;
                }
            }

            // No known provider matches: fall back to "Default DNS" (the system's own current DNS) if one was detected
            string fallback = currentDnsAddresses.Count > 0 ? "Default DNS" : "Custom";
            DnsServerComboBox.SelectedItem = fallback;
            originalDnsProvider = fallback;
            isUpdatingFromCombo = false;
        }

        private void DnsServerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Guard against reentrancy: this handler must not re-run its side effects
            // (SetIp + PerformPingTest) when the SelectedItem was set programmatically
            // by MatchDnsToComboBox() or CancelButton_Click(), which already handle
            // their own IP/ping updates. Without this, those callers and this handler
            // each fire PerformPingTest for the same address, racing two concurrent
            // ping tasks against the same resolve-time label.
            if (isUpdatingFromCombo) return;
            if (DnsServerComboBox.SelectedItem == null) return;

            isUpdatingFromCombo = true;
            var selectedServer = DnsServerComboBox.SelectedItem.ToString();
            DnsServerComboBox.Text = selectedServer;

            if (dnsServers.TryGetValue(selectedServer, out var dns))
            {
                SetIp(primaryOctets, dns.primary);
                SetIp(secondaryOctets, dns.secondary);

                if (!string.IsNullOrEmpty(dns.primary))
                    PerformPingTest(dns.primary, true);
                else
                    PrimaryResolveLabel.Text = "Resolve time: --";

                if (!string.IsNullOrEmpty(dns.secondary))
                    PerformPingTest(dns.secondary, false);
                else
                    SecondaryResolveLabel.Text = "Resolve time: --";
            }
            isUpdatingFromCombo = false;
            CheckIfChanged();
        }

        #endregion

        #region Segmented IP Address Input

        // Wires up auto-advance, backspace navigation, digit filtering and paste
        // support for a group of four octet boxes that together form one IP address.
        private void SetupOctetGroup(TextBox[] boxes, bool isPrimary)
        {
            for (int i = 0; i < boxes.Length; i++)
            {
                var box = boxes[i];
                var next = i < boxes.Length - 1 ? boxes[i + 1] : null;
                var prev = i > 0 ? boxes[i - 1] : null;

                box.PreviewTextInput += (s, e) => OctetPreviewTextInput(box, e);
                box.PreviewKeyDown += (s, e) => OctetPreviewKeyDown(box, prev, e);
                box.TextChanged += (s, e) =>
                {
                    // Only auto-advance focus for real user typing — during a programmatic
                    // SetIp() fill (provider selection, cancel, startup load) this would
                    // otherwise steal keyboard focus into an octet box mid-update.
                    if (!isUpdatingFromCombo) OctetAutoAdvance(box, next);
                    OnDnsOctetsChanged(isPrimary);
                };
                DataObject.AddPastingHandler(box, (s, e) => OctetPasting(boxes, i, e));
            }
        }

        private static void OctetPreviewTextInput(TextBox box, TextCompositionEventArgs e)
        {
            if (!e.Text.All(char.IsDigit))
            {
                e.Handled = true;
                return;
            }

            // Use SelectionStart (not CaretIndex) to insert: after Remove() shortens the
            // string, CaretIndex can still point past its new end (e.g. selecting all text
            // in a box and typing leaves CaretIndex at the old length), which throws
            // ArgumentOutOfRangeException from Insert(). SelectionStart is always within
            // bounds of the post-removal string.
            string remaining = box.Text.Remove(box.SelectionStart, box.SelectionLength);
            string prospective = remaining.Insert(box.SelectionStart, e.Text);
            if (prospective.Length > 3 || (int.TryParse(prospective, out int value) && value > 255))
            {
                e.Handled = true;
            }
        }

        private static void OctetPreviewKeyDown(TextBox box, TextBox prev, KeyEventArgs e)
        {
            if (e.Key == Key.Back && box.CaretIndex == 0 && box.SelectionLength == 0 && prev != null)
            {
                prev.Focus();
                prev.CaretIndex = prev.Text.Length;
                e.Handled = true;
            }
        }

        private static void OctetAutoAdvance(TextBox box, TextBox next)
        {
            if (next == null) return;

            bool reachedMaxLength = box.Text.Length == 3;
            bool noRoomForAnotherDigit = box.Text.Length == 2 && int.TryParse(box.Text, out int value) && value >= 26;

            if (reachedMaxLength || noRoomForAnotherDigit)
            {
                next.Focus();
                next.CaretIndex = next.Text.Length;
            }
        }

        // Splits a pasted "a.b.c.d" style address across the remaining octet boxes.
        private static void OctetPasting(TextBox[] boxes, int startIndex, DataObjectPastingEventArgs e)
        {
            if (!e.DataObject.GetDataPresent(DataFormats.Text)) return;

            string text = (string)e.DataObject.GetData(DataFormats.Text);
            var parts = text.Split('.').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
            if (parts.Length == 0) return;

            e.CancelCommand();

            int lastFilled = -1;
            for (int i = 0; i < parts.Length && (startIndex + i) < boxes.Length; i++)
            {
                if (int.TryParse(parts[i], out int octetValue) && octetValue >= 0 && octetValue <= 255)
                {
                    boxes[startIndex + i].Text = octetValue.ToString();
                    lastFilled = startIndex + i;
                }
            }

            if (lastFilled >= 0)
            {
                boxes[lastFilled].Focus();
                boxes[lastFilled].CaretIndex = boxes[lastFilled].Text.Length;
            }
        }

        private static string ComposeIp(TextBox[] boxes) => string.Join(".", boxes.Select(b => b.Text));

        private static bool AnyOctetFilled(TextBox[] boxes) => boxes.Any(b => !string.IsNullOrEmpty(b.Text));

        private static bool AllOctetsFilled(TextBox[] boxes) => boxes.All(b => !string.IsNullOrEmpty(b.Text));

        // Returns "" when the group is completely empty so comparisons against the
        // original (also "") DNS values behave the same way the single-textbox version did.
        private static string GetIpText(TextBox[] boxes) => AnyOctetFilled(boxes) ? ComposeIp(boxes) : "";

        private static void SetIp(TextBox[] boxes, string ip)
        {
            var parts = (ip ?? "").Split('.');
            for (int i = 0; i < boxes.Length; i++)
            {
                boxes[i].Text = i < parts.Length ? parts[i] : "";
            }
        }

        private void OnDnsOctetsChanged(bool isPrimary)
        {
            var boxes = isPrimary ? primaryOctets : secondaryOctets;
            bool pingRunning = isPrimary ? isPrimaryPingRunning : isSecondaryPingRunning;

            // Each octet box already restricts input to 0-255, so only evaluate once the
            // address is fully typed — avoids flashing "invalid" while the user is mid-entry.
            if (!isUpdatingFromCombo && !pingRunning && AllOctetsFilled(boxes))
            {
                string composedIp = ComposeIp(boxes);
                if (IsValidIpAddress(composedIp))
                {
                    DnsServerComboBox.SelectedItem = "Custom"; // Select by name now that Custom no longer sits last in the list
                    PerformPingTest(composedIp, isPrimary);
                }
            }
            CheckIfChanged();
        }

        private void SetResolveLabel(bool isPrimary, string text)
        {
            if (isPrimary) PrimaryResolveLabel.Text = text;
            else SecondaryResolveLabel.Text = text;
        }

        #endregion

        #region Change Tracking

        private void CheckIfChanged()
        {
            bool hasChanged = GetIpText(primaryOctets) != originalPrimaryDns ||
                               GetIpText(secondaryOctets) != originalSecondaryDns ||
                               selectedAdapter != originalAdapter ||
                               (string)DnsServerComboBox.SelectedItem != originalDnsProvider;

            if (hasChanged) EnableCancelButton();
            else DisableCancelButton();

            // Any edit means the "Flushed" status no longer reflects the current settings
            if (hasChanged) FlushDnsButton.Content = "Flush DNS";
        }

        private void EnableCancelButton()
        {
            CancelButton.IsEnabled = true;
            CancelButton.Opacity = 1.0;
        }

        private void DisableCancelButton()
        {
            CancelButton.IsEnabled = false;
            CancelButton.Opacity = 0.6;
        }

        #endregion

        #region Ping Testing

        private void PerformPingTest(string ipAddress, bool isPrimary)
        {
            if (isPrimary) isPrimaryPingRunning = true;
            else isSecondaryPingRunning = true;

            Task.Run(async () => await ExecutePingTest(ipAddress, isPrimary));
        }

        private async Task ExecutePingTest(string ipAddress, bool isPrimary)
        {
            try
            {
                var ping = await PingDnsServer(ipAddress);
                UpdateResolveTime(ping >= 0 ? $"Resolve time: {ping}ms" : "DNS address not found", isPrimary);
            }
            catch
            {
                UpdateResolveTime("Resolve time: error", isPrimary);
            }
            finally
            {
                if (isPrimary) isPrimaryPingRunning = false;
                else isSecondaryPingRunning = false;
            }
        }

        private async Task<long> PingDnsServer(string ipAddress)
        {
            try
            {
                using (var ping = new Ping())
                {
                    var reply = await ping.SendPingAsync(ipAddress, 5000);
                    return reply.Status == IPStatus.Success ? reply.RoundtripTime : -1;
                }
            }
            catch
            {
                return -1;
            }
        }

        private void UpdateResolveTime(string status, bool isPrimary)
        {
            Dispatcher.Invoke(() => SetResolveLabel(isPrimary, status));
        }

        private void FastestDnsButton_Click(object sender, RoutedEventArgs e)
        {
            // Disable immediately (synchronously, on the UI thread) rather than inside the
            // dispatched async body — otherwise a fast double-click can start two concurrent
            // scans before the first disable takes effect.
            FastestDnsButton.IsEnabled = false;
            Task.Run(async () => await FindFastestListedDns());
        }

        // Pings every DNS provider in the dropdown (including the detected "Default DNS"),
        // then just selects the fastest one and fills the IP fields — it does not apply it.
        private async Task FindFastestListedDns()
        {
            Dispatcher.Invoke(() =>
            {
                PrimaryResolveLabel.Text = "Searching...";
                SecondaryResolveLabel.Text = "Searching...";
            });

            try
            {
                // Only providers with a real primary address are worth testing ("Custom" is always blank)
                var candidates = dnsServers.Where(kv => !string.IsNullOrWhiteSpace(kv.Value.primary)).ToList();

                // Ping every candidate concurrently rather than one-at-a-time — same worst case
                // per ping, but the whole scan takes as long as the single slowest ping instead
                // of the sum of all of them. Task.WhenAll preserves the original ordering, so
                // the tie-break below (first candidate in this order wins) is unchanged.
                var pingResults = await Task.WhenAll(candidates.Select(async c =>
                    (Provider: c.Key, Dns: c.Value, Ping: await PingDnsServer(c.Value.primary))));

                string bestProvider = null;
                (string primary, string secondary) bestDns = ("", "");
                long bestPing = long.MaxValue;

                foreach (var result in pingResults)
                {
                    if (result.Ping >= 0 && result.Ping < bestPing)
                    {
                        bestPing = result.Ping;
                        bestProvider = result.Provider;
                        bestDns = result.Dns;
                    }
                }

                Dispatcher.Invoke(() =>
                {
                    if (bestProvider != null)
                    {
                        isUpdatingFromCombo = true;
                        DnsServerComboBox.SelectedItem = bestProvider;
                        SetIp(primaryOctets, bestDns.primary);
                        SetIp(secondaryOctets, bestDns.secondary);
                        isUpdatingFromCombo = false;

                        // Result is shown directly in the fields/labels, so no message box is needed here.
                        PrimaryResolveLabel.Text = $"Resolve time: {bestPing}ms";
                        SecondaryResolveLabel.Text = "Resolve time: --";
                        CheckIfChanged();

                        if (!string.IsNullOrWhiteSpace(bestDns.secondary))
                            PerformPingTest(bestDns.secondary, false);
                    }
                    else
                    {
                        PrimaryResolveLabel.Text = "DNS address not found";
                        SecondaryResolveLabel.Text = "DNS address not found";
                        MessageBox.Show("Could not reach any DNS server on the list.", "Fastest DNS", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }

                    FastestDnsButton.IsEnabled = true;
                });
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    MessageBox.Show($"Error finding fastest DNS: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    PrimaryResolveLabel.Text = "Resolve time: error";
                    SecondaryResolveLabel.Text = "Resolve time: error";
                    FastestDnsButton.IsEnabled = true;
                });
            }
        }

        #endregion

        #region Validation

        private bool IsValidIpAddress(string ipAddress)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                return false;

            const string ipPattern = @"^(([0-9]|[1-9][0-9]|1[0-9]{2}|2[0-4][0-9]|25[0-5])\.){3}([0-9]|[1-9][0-9]|1[0-9]{2}|2[0-4][0-9]|25[0-5])$";
            return Regex.IsMatch(ipAddress, ipPattern);
        }

        #endregion

        #region Apply / Cancel / Flush

        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            var primaryDns = GetIpText(primaryOctets);
            var secondaryDns = GetIpText(secondaryOctets);

            if (!IsValidIpAddress(primaryDns))
            {
                MessageBox.Show("Please enter a valid Primary DNS address.", "Invalid Input", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!string.IsNullOrWhiteSpace(secondaryDns) && !IsValidIpAddress(secondaryDns))
            {
                MessageBox.Show("Please enter a valid Secondary DNS address.", "Invalid Input", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ApplyDnsSettings(primaryDns, secondaryDns);
        }

        private void ApplyDnsSettings(string primaryDns, string secondaryDns)
        {
            try
            {
                List<NetworkInterface> adaptersToUpdate = selectedAdapter == "All Adapters"
                    ? networkAdapters
                    : networkAdapters.Where(a => a.Name == selectedAdapter).ToList();

                if (adaptersToUpdate.Count == 0)
                    throw new Exception("No network adapters found to update.");

                foreach (var adapter in adaptersToUpdate)
                {
                    SetDnsForAdapter(adapter.Name, primaryDns, secondaryDns);
                }

                MessageBox.Show($"DNS settings applied successfully to {adaptersToUpdate.Count} adapter(s)!", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                PrimaryResolveLabel.Text = "Resolve time: applied";
                SecondaryResolveLabel.Text = "Resolve time: applied";

                // Update original values after successful application
                originalPrimaryDns = primaryDns;
                originalSecondaryDns = secondaryDns;
                originalAdapter = selectedAdapter;
                originalDnsProvider = (string)DnsServerComboBox.SelectedItem;
                DisableCancelButton();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error applying DNS settings: {ex.Message}\n\nNote: This application requires administrator privileges.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SetDnsForAdapter(string interfaceName, string primaryDns, string secondaryDns)
        {
            try
            {
                RunNetsh($"interface ip set dns name=\"{interfaceName}\" static {primaryDns}", "Failed to set primary DNS.");

                if (!string.IsNullOrWhiteSpace(secondaryDns) && IsValidIpAddress(secondaryDns))
                {
                    RunNetsh($"interface ip add dns name=\"{interfaceName}\" {secondaryDns}", "Failed to set secondary DNS.");
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"Error setting DNS for {interfaceName}: {ex.Message}");
            }
        }

        private static void RunNetsh(string arguments, string failureMessage)
        {
            var processInfo = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };

            using (var proc = Process.Start(processInfo))
            {
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                    throw new Exception(failureMessage);
            }
        }

        private void FlushDnsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var processInfo = new ProcessStartInfo
                {
                    FileName = "ipconfig",
                    Arguments = "/flushdns",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };

                using (var proc = Process.Start(processInfo))
                {
                    proc.WaitForExit();
                    if (proc.ExitCode == 0)
                    {
                        PrimaryResolveLabel.Text = "Resolve time: flushed";
                        SecondaryResolveLabel.Text = "Resolve time: flushed";
                        FlushDnsButton.Content = "Flushed";
                    }
                    else
                    {
                        throw new Exception("Failed to flush DNS cache.");
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error flushing DNS: {ex.Message}\n\nNote: This requires administrator privileges.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            isUpdatingFromCombo = true;

            // Restore original values
            SetIp(primaryOctets, originalPrimaryDns);
            SetIp(secondaryOctets, originalSecondaryDns);
            SelectAdapterByName(originalAdapter);
            DnsServerComboBox.SelectedItem = originalDnsProvider;
            selectedAdapter = originalAdapter;

            // Refresh ping if original DNS is valid
            if (IsValidIpAddress(originalPrimaryDns))
                PerformPingTest(originalPrimaryDns, true);
            else
                PrimaryResolveLabel.Text = "Resolve time: --";

            if (IsValidIpAddress(originalSecondaryDns))
                PerformPingTest(originalSecondaryDns, false);
            else
                SecondaryResolveLabel.Text = "Resolve time: --";

            isUpdatingFromCombo = false;
            DisableCancelButton();
        }

        #endregion

        #region Tab Navigation

        private void DnsTabButton_Click(object sender, RoutedEventArgs e) => ShowTab(showDns: true);

        private void ToolsTabButton_Click(object sender, RoutedEventArgs e) => ShowTab(showDns: false);

        private void ShowTab(bool showDns)
        {
            DnsTabPanel.Visibility = showDns ? Visibility.Visible : Visibility.Collapsed;
            ToolsTabPanel.Visibility = showDns ? Visibility.Collapsed : Visibility.Visible;
            DnsTabButton.Style = (Style)FindResource(showDns ? "TabButtonActive" : "TabButtonInactive");
            ToolsTabButton.Style = (Style)FindResource(showDns ? "TabButtonInactive" : "TabButtonActive");
        }

        #endregion

        #region Network Tools

        // Runs a command hidden and reports failure via exit code, mirroring RunNetsh's contract
        // but for tools whose executable isn't netsh (ipconfig, nbtstat, cmd, etc.).
        private static void RunTool(string fileName, string arguments, string failureMessage)
        {
            var processInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };

            using (var proc = Process.Start(processInfo))
            {
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                    throw new Exception(failureMessage);
            }
        }

        // Simple pairing of a checkbox's checked state with the command it runs.
        private class ToolAction
        {
            public bool Run;
            public Action Action;
            public string Label;
        }

        private void RunRepairButton_Click(object sender, RoutedEventArgs e)
        {
            var actions = new List<ToolAction>
            {
                new ToolAction { Run = ResetTcpIpCheck.IsChecked == true, Label = "Reset TCP/IP",
                    Action = () => RunTool("netsh", "int ip reset", "Failed to reset TCP/IP.") },
                new ToolAction { Run = RepairWinsockCheck.IsChecked == true, Label = "Repair Winsock",
                    Action = () => RunTool("netsh", "winsock reset", "Failed to repair Winsock.") },
                new ToolAction { Run = RenewIpCheck.IsChecked == true, Label = "Renew IP",
                    Action = () =>
                    {
                        RunTool("ipconfig", "/release", "Failed to release IP.");
                        RunTool("ipconfig", "/renew", "Failed to renew IP.");
                    } },
                new ToolAction { Run = FlushArpCheck.IsChecked == true, Label = "Flush ARP cache",
                    Action = () => RunTool("netsh", "interface ip delete arpcache", "Failed to flush ARP cache.") },
                new ToolAction { Run = RenewWinsCheck.IsChecked == true, Label = "Renew WINS registration",
                    Action = () => RunTool("nbtstat", "-RR", "Failed to renew WINS registration.") },
            };

            RunSelectedTools(actions, "Reset TCP/IP and Repair Winsock usually require a restart to fully take effect.");
        }

        private void RunAdvancedButton_Click(object sender, RoutedEventArgs e)
        {
            var actions = new List<ToolAction>
            {
                new ToolAction { Run = ResetFirewallCheck.IsChecked == true, Label = "Reset firewall",
                    Action = () => RunTool("netsh", "advfirewall reset", "Failed to reset the firewall.") },
                new ToolAction { Run = ResetProxyCheck.IsChecked == true, Label = "Reset proxy config",
                    Action = () => RunTool("netsh", "winhttp reset proxy", "Failed to reset proxy configuration.") },
                new ToolAction { Run = RepairSslCheck.IsChecked == true, Label = "Repair SSL / crypto",
                    Action = () =>
                    {
                        RunTool("net", "stop CryptSvc", "Failed to stop the Cryptographic Services.");
                        RunTool("net", "start CryptSvc", "Failed to restart the Cryptographic Services.");
                    } },
                new ToolAction { Run = RestoreHostsCheck.IsChecked == true, Label = "Restore hosts file",
                    Action = () => RestoreDefaultHostsFile() },
                new ToolAction { Run = NetworkVisibilityCheck.IsChecked == true, Label = "Network visibility",
                    Action = () => RunTool("netsh", "advfirewall firewall set rule group=\"Network Discovery\" new enable=Yes", "Failed to enable network discovery.") },
            };

            RunSelectedTools(actions, "Resetting the firewall clears any custom rules you've added.");
        }

        // Shared runner: confirms with the user, runs each checked action, and reports the outcome.
        private void RunSelectedTools(List<ToolAction> actions, string warning)
        {
            var toRun = actions.Where(a => a.Run).ToList();
            if (toRun.Count == 0)
            {
                MessageBox.Show("Select at least one item to run.", "Nothing selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"This will run: {string.Join(", ", toRun.Select(a => a.Label))}.\n\n{warning}\n\nContinue?",
                "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            var failures = new List<string>();
            foreach (var item in toRun)
            {
                try
                {
                    item.Action();
                    toolLog.Insert(0, $"{DateTime.Now:HH:mm:ss} — {item.Label}: done");
                }
                catch (Exception ex)
                {
                    failures.Add($"{item.Label}: {ex.Message}");
                    toolLog.Insert(0, $"{DateTime.Now:HH:mm:ss} — {item.Label}: failed ({ex.Message})");
                }
            }

            if (failures.Count > 0)
                MessageBox.Show("Some steps failed:\n\n" + string.Join("\n", failures) + "\n\nNote: these require administrator privileges.",
                    "Completed with errors", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private static void RestoreDefaultHostsFile()
        {
            string hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
            string defaultContent =
                "# Copyright (c) 1993-2009 Microsoft Corp.\r\n" +
                "#\r\n" +
                "# This is a sample HOSTS file used by Microsoft TCP/IP for Windows.\r\n" +
                "#\r\n" +
                "# 127.0.0.1       localhost\r\n" +
                "# ::1             localhost\r\n";
            File.WriteAllText(hostsPath, defaultContent);
        }

        #endregion

        #region Window Chrome

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        // Tab is only meaningful for moving between the DNS octet boxes; block it everywhere else
        // so it can't tab through other controls or leave the window.
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Tab) return;

            bool focusInDnsOctets = Keyboard.FocusedElement is TextBox tb &&
                                     (primaryOctets.Contains(tb) || secondaryOctets.Contains(tb));

            if (!focusInDnsOctets) e.Handled = true;
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                this.DragMove();
            }
            catch
            {
                // Silently ignore if drag fails (e.g. mouse released mid-call)
            }
        }

        #endregion
    }
}
