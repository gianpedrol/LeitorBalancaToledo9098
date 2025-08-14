using System;
using System.Text;
using System.Text.Json;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace LeitorToledo
{
    public class ScalePayload
    {
        public string ScaleId { get; set; } = default!;
        public decimal Peso { get; set; }
        public DateTime Data { get; set; }
    }

    class Program
    {
        // P/Invoke da P05.dll
        [DllImport("P05.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int AbrePorta(int porta, int baudRate, int dataBits, int paridade);

        [DllImport("P05.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int FechaPorta();

        [DllImport("P05.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        static extern int PegaPeso(int opcaoEscrita, StringBuilder peso, string diretorio);

        static async Task Main()
        {
            // 1) Carrega configurações
            var cfg = new ConfigurationBuilder()
                .AddJsonFile("appsettings.json", optional: false)
                .Build();

            string apiUrl = cfg["ApiUrl"]!;
            string scaleId = cfg["ScaleId"]!;
            string portName = cfg["PortName"]!;
            int portaCom = int.Parse(portName.Replace("COM", ""), CultureInfo.InvariantCulture);
            int baudRateCode = int.Parse(cfg["BaudRate"]!, NumberStyles.Integer, CultureInfo.InvariantCulture);
            int dataBitsCode = int.Parse(cfg["DataBits"]!, NumberStyles.Integer, CultureInfo.InvariantCulture);
            int parityCode = int.Parse(cfg["Parity"]!, NumberStyles.Integer, CultureInfo.InvariantCulture);
            int pollingIntervalMs = int.Parse(cfg["PollingIntervalMs"]!, NumberStyles.Integer, CultureInfo.InvariantCulture);
            int decimalPlaces = int.Parse(cfg["DecimalPlaces"]!, NumberStyles.Integer, CultureInfo.InvariantCulture);

            decimal divisor = (decimal)Math.Pow(10, decimalPlaces);
            string fmt = "F" + decimalPlaces;  // ex: "F2"

            using var http = new HttpClient();
            string token = cfg["Token"];

            http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            decimal? lastPeso = null;
            var buf = new StringBuilder(6);

            Console.WriteLine("Pressione ESC a qualquer momento para encerrar.\n");

            // 2) Loop de leitura
            while (true)
            {
                // quebre no ESC
                if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Escape)
                    break;

                // reabre a porta
                int aberto = AbrePorta(portaCom, baudRateCode, dataBitsCode, parityCode);
                if (aberto != 1)
                {
                    Console.WriteLine($"❌ AbrePorta retornou {aberto}");
                }
                else
                {
                    buf.Clear();
                    int status = PegaPeso(1, buf, "");
                    string raw = buf.ToString().Trim();

                    if (status == 1 &&
                        decimal.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bruto))
                    {
                        decimal peso = bruto / divisor;
                        // só enviar se mudou
                        if (lastPeso == null || peso != lastPeso.Value)
                        {
                            lastPeso = peso;
                            string pesoFmt = peso.ToString(fmt, CultureInfo.InvariantCulture);
                            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Peso = {pesoFmt} kg → enviando API...");

                            var payload = new ScalePayload
                            {
                                ScaleId = scaleId,
                                Peso = peso,
                                Data = DateTime.UtcNow
                            };
                            string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
                            {
                                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                            });
                            var content = new StringContent(json, Encoding.UTF8, "application/json");
                            try
                            {
                                using var resp = await http.PostAsync(apiUrl, content);
                                Console.WriteLine($"             [HTTP {(int)resp.StatusCode}]");
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"             Erro HTTP: {ex.Message}");
                            }
                        }
                    }
                    else
                    {
                        Console.WriteLine($"⚠ Leitura falhou (status {status}, raw='{raw}')");
                    }

                    // fecha a porta antes do próximo ciclo
                    int fechado = FechaPorta();
                    // opcional, para debug:
                    // Console.WriteLine($"[DEBUG] FechaPorta retornou {fechado}");
                }

                Thread.Sleep(pollingIntervalMs);
            }

            Console.WriteLine("\nEncerrando... (portas já fechadas)");
        }
    }
}
