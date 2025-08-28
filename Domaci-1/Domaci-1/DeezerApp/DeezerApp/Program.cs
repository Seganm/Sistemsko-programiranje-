using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DeezerMultithreadServer
{
    //zadatak sadrzi samo JSON
    //kao iz weba
    //dotnet build
    //dotnet bin\Debug
    //.\DeezerApp.exe

    //https://api.deezer.com/search?q=artist:%22michael%20jackson%22
    //https://api.deezer.com/search?q=artist%3A%22coldplay%22 
    //pretraga se vrsi na osnovu bilo koje reci koja se napise u searchu

    class Program
    {
        static void Main(string[] args)
        {//startujemo server
            WebServer.Start();
        }
    }

    public static class WebServer
    {
        private static TcpListener listener;//tcp
        //thread
        private static readonly ConcurrentDictionary<string, string> Cache = new ConcurrentDictionary<string, string>();
        //da ne budu logovi izmesani u vise niti
        private static readonly object logLock = new object();
        //mutex za kriticne sekcije
        private static readonly Mutex mutex = new Mutex();
        //semafor za ogranicanje broja istovremenih klijenata - 5 max
        private static readonly SemaphoreSlim semaphore = new SemaphoreSlim(5);
        private const int Port = 8080;

        public static void Start()
        {
            listener = new TcpListener(IPAddress.Any, Port);
            listener.Start();
            Log($"Server pokrenut na portu {Port}.");

            while (true)
            {
                //AcceptTCpClient() - blokirajuci boziv
                var client = listener.AcceptTcpClient();

                //ubacuje se u thread pool
                //alternativa 1: - ThreadPool
                //ThreadPool.QueueUserWorkItem(HandleClient, client);

                //alternativa 2- klasicna nit:
                Thread t = new Thread(() => HandleClient(client));
                t.Start();
            }
        }

        //otvaranje klijenta
        private static void HandleClient(object obj)
        {
            //ogranicavamo broj isotvremenih klijenata
            semaphore.Wait();

            try
            {
                TcpClient client = obj as TcpClient;
                Stream stream = null;
                StreamReader reader = null;
                StreamWriter writer = null;

                try
                {
                    stream = client.GetStream();
                    reader = new StreamReader(stream);
                    writer = new StreamWriter(stream) { AutoFlush = true };
                    //cita prvi red HTTP zahteva
                    var requestLine = reader.ReadLine();
                    if (string.IsNullOrEmpty(requestLine)) return;
                    Log($"Zahtev: {requestLine}");

                    var tokens = requestLine.Split(' ');
                    //da li imamo dva tokena
                    //odnosno da li smo pozvali metodu get
                    if (tokens.Length < 2 || tokens[0] != "GET")
                    {
                        WriteResponse(writer, "400 Bad Request", JsonError("Invalid request."));
                        return;
                    }

                    //ignorisi favicon
                    var requestPath = tokens[1];
                    // Provera da li ruta počinje sa /search i ima parametar q
                    if (requestPath == "/favicon.ico")
                    {
                        // možeš samo da prekineš obradu
                        return;
                    }
                    if (!requestPath.StartsWith("/search") || !requestPath.Contains("q="))
                    {
                        WriteResponse(writer, "400 Bad Request", JsonError("Nedostaje ili nevalidan 'q' parameter."));
                        return;
                    }

                    //// alternativa 1: mutex
                    //mutex.WaitOne();
                    //try
                    //{
                    //    if (Cache.TryGetValue(requestPath, out var cachedResponse))
                    //    {
                    //        WriteResponse(writer, "200 OK", cachedResponse);
                    //        Log($"Cache HIT: {requestPath}");
                    //        return;
                    //    }
                    //}
                    //finally
                    //{
                    //    mutex.ReleaseMutex();
                    //}

                    //alternativa 2: lock
                    lock (Cache)
                        {
                            if (Cache.TryGetValue(requestPath, out var cachedResponse))
                            {
                                WriteResponse(writer, "200 OK", cachedResponse);
                                Log($"Cache HIT: {requestPath}");
                                return;
                            }
                        }

                    //ukoliko ne postoji zovemo FetchDeezerData
                    var data = FetchDeezerData(requestPath);

                    // Parsiramo JSON koji vraca api Deezer
                    using (var doc = JsonDocument.Parse(data))
                    {
                        if (doc.RootElement.TryGetProperty("data", out JsonElement dataElement) && dataElement.GetArrayLength() == 0)
                        {
                            WriteResponse(writer, "404 Not Found", JsonError("Nisu pronadjene pesme."));
                            return;
                        }
                        else if (doc.RootElement.TryGetProperty("greska", out JsonElement errorElement))
                        {
                            var message = errorElement.GetProperty("message").GetString();
                            WriteResponse(writer, "400 Bad Request", JsonError($"Deezer API greska: {message}"));
                            Log($"Deezer API greska: {message}");
                            return;
                        }
                    }

                    // Lock za upis u keš (alternative mutex ili ConcurrentDictionary)
                    lock (Cache)
                    {
                        Cache[requestPath] = data;
                    }

                    WriteResponse(writer, "200 OK", data);
                }
                catch (Exception ex)
                {
                    Log($"Greska kod klijenta: {ex.Message}");
                    if (writer != null)
                        WriteResponse(writer, "500 Internal Server Error", JsonError("Internal server error."));
                }
                finally
                {
                    if (writer != null) writer.Dispose();
                    if (reader != null) reader.Dispose();
                    if (stream != null) stream.Dispose();
                    if (client != null) client.Close();
                }
            }
            finally
            {
                // Oslobađanje semafora
                semaphore.Release();
            }
        }

        //Pravimo Json poruku
        private static string JsonError(string message)
        {
            return JsonSerializer.Serialize(new { error = message });
        }

        //uzimamo podatke sa Deezera
        private static string FetchDeezerData(string requestPath)
        {
            try
            {
                var queryPart = WebUtility.UrlDecode(requestPath.TrimStart('/').Replace("search?", ""));
                var deezerUrl = $"https://api.deezer.com/search?{queryPart}";

                //blokiramo nit dok se poziv ne zavrsi
                using (var client = new WebClient())
                {
                    var response = client.DownloadString(deezerUrl);
                    return response;
                }
            }
            catch (Exception ex)
            {
                Log($"Error fetching from Deezer: {ex.Message}");
                return JsonError($"Error fetching from Deezer: {ex.Message}");
            }
        }

        //pisemo HTTP odgovor
        private static void WriteResponse(StreamWriter writer, string status, string content)
        {
            writer.WriteLine($"HTTP/1.1 {status}");
            writer.WriteLine("Content-Type: application/json; charset=UTF-8");
            writer.WriteLine($"Content-Length: {Encoding.UTF8.GetByteCount(content)}");
            writer.WriteLine();
            writer.WriteLine(content);
        }

        //Log funkcija za mesanje logovoa u vise niti
        private static void Log(string message)
        {
            lock (logLock)
            {
                Console.WriteLine($"[{DateTime.Now}] {message}");
            }
        }
    }
}
