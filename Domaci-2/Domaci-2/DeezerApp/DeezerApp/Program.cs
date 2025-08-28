using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

class Program
{
    // Strukturno bolji od Zad1.
    // Zadatak ima JSON + HTML
    // Kao iz weba
    // dotnet build
    // dotnet bin\Debug
    // .\DeezerApp.exe

    private static readonly HttpClient httpClient = new HttpClient();
    // Za niti
    private static readonly ConcurrentDictionary<string, string> cache = new ConcurrentDictionary<string, string>();
    private static readonly object cacheLock = new object();
    private static readonly SemaphoreSlim semaphoreSlim = new SemaphoreSlim(1,1);

    static void Main()
    {
        TcpListener server = new TcpListener(IPAddress.Any, 8080);
        server.Start();
        Console.WriteLine("Server pokrenut na portu 8080");

        while (true)
        {
            TcpClient client = server.AcceptTcpClient();

            // ALTERNATIVA 1: Klasična nit
            //Thread t = new Thread(() => HandleClientAsync(client).Wait());
            //t.Start();

            //ALTERNATIVA 2: Task
            Task.Run(() => HandleClientAsync(client));
        }
    }

    private static async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        using (NetworkStream stream = client.GetStream())
        using (StreamReader reader = new StreamReader(stream))
        {
            try
            {
                string requestLine = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(requestLine))
                    return;

                Console.WriteLine("Zahtev: " + requestLine);
                string[] tokens = requestLine.Split(' ');

                if (tokens.Length < 2 || tokens[0] != "GET")
                {
                    await SendResponseAsync(stream, "<h2>400 Bad Request</h2>", "text/html", "400 Bad Request");
                    return;
                }

                string path = tokens[1];
                if (path == "/favicon.ico")
                {
                    await SendResponseAsync(stream, "<h2>No favicon</h2>", "text/html", "200 OK");
                    return;
                }

                string responseContent;
                // ALTERNATIVA 1: ConcurrentDictionary
                if (cache.TryGetValue(path, out responseContent))
                {
                    Console.WriteLine("Cache HIT (ConcurrentDictionary): " + path);
                }
                else
                {
                    Console.WriteLine("Cache MISS (ConcurrentDictionary): " + path);
                    if (path.StartsWith("/search"))
                        responseContent = await FetchSearchResults(path);
                    else
                        responseContent = await FetchFromDeezer(path);

                    cache[path] = responseContent;
                }


                //ALTERNATIVA 3: Mutex - sinhronizacija

                //semaphoreSlim.Wait();
                //try
                //{
                //    if (!cache.TryGetValue(path, out responseContent))
                //    {
                //        Console.WriteLine("Cache MISS (mutex): " + path);
                //        if (path.StartsWith("/search"))
                //            responseContent = await FetchSearchResults(path);
                //        else
                //            responseContent = await FetchFromDeezer(path);

                //        cache[path] = responseContent;
                //    }
                //    else
                //    {
                //        Console.WriteLine("Cache HIT (mutex): " + path);
                //    }
                //}
                //finally
                //{
                //    semaphoreSlim.Release();
                //}


                if (responseContent.Contains("Pesma nije pronađena"))
                {
                    await SendResponseAsync(stream, responseContent, "text/html", "404 Not Found");
                }
                else
                {
                    await SendResponseAsync(stream, responseContent, "text/html", "200 OK");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Greška: " + ex.Message);
            }
        }
    }

    private static async Task<string> FetchSearchResults(string path)
    {
        try
        {
            string query = WebUtility.UrlDecode(path);
            int qIndex = query.IndexOf("?q=");
            if (qIndex == -1)
                return "<html><body><h2>400 Bad Request - query parametar nedostaje</h2></body></html>";

            string searchQuery = query.Substring(qIndex + 3);
            string apiUrl = "https://api.deezer.com/search?q=" + WebUtility.UrlEncode(searchQuery);
            string json = await httpClient.GetStringAsync(apiUrl);

            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("data", out JsonElement dataArray) && dataArray.ValueKind == JsonValueKind.Array)
                {
                    if (dataArray.GetArrayLength() == 0)
                        return "<html><body><h2>Pesma nije pronađena</h2></body></html>";

                    var htmlBuilder = new StringBuilder();
                    htmlBuilder.Append($"<html><body><h2>Rezultati za: {WebUtility.HtmlEncode(searchQuery)}</h2><ul style='list-style:none;padding:0;'>");

                    foreach (var item in dataArray.EnumerateArray())
                    {
                        string title = item.GetProperty("title").GetString();
                        string artist = item.GetProperty("artist").GetProperty("name").GetString();
                        string album = item.GetProperty("album").GetProperty("title").GetString();
                        string coverUrl = item.GetProperty("album").GetProperty("cover_small").GetString();

                        htmlBuilder.Append("<li style='margin-bottom:15px; display:flex; align-items:center;'>");
                        htmlBuilder.Append($"<img src='{WebUtility.HtmlEncode(coverUrl)}' alt='Album cover' style='width:50px; height:50px; margin-right:15px;' />");
                        htmlBuilder.Append($"<div><b>{WebUtility.HtmlEncode(title)}</b><br/>");
                        htmlBuilder.Append($"{WebUtility.HtmlEncode(artist)}<br/>");
                        htmlBuilder.Append($"<i>Album:</i> {WebUtility.HtmlEncode(album)}</div>");
                        htmlBuilder.Append("</li>");
                    }
                    htmlBuilder.Append("</ul></body></html>");
                    return htmlBuilder.ToString();
                }
                else
                {
                    return $"<html><body><h2>Rezultati za: {WebUtility.HtmlEncode(searchQuery)}</h2><pre>{WebUtility.HtmlEncode(json)}</pre></body></html>";
                }
            }
        }
        catch (Exception ex)
        {
            return $"<html><body><h2>Greška pri pretrazi:</h2><pre>{WebUtility.HtmlEncode(ex.Message)}</pre></body></html>";
        }
    }

    private static async Task<string> FetchFromDeezer(string path)
    {
        try
        {
            string apiUrl = "https://api.deezer.com" + path;
            string json = await httpClient.GetStringAsync(apiUrl);

            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;

                if (root.TryGetProperty("data", out JsonElement dataArray) && dataArray.ValueKind == JsonValueKind.Array)
                {
                    var htmlBuilder = new StringBuilder();
                    htmlBuilder.Append("<html><body><h2>Podaci sa Deezer API-ja</h2><ul style='list-style:none;padding:0;'>");

                    foreach (var item in dataArray.EnumerateArray())
                    {
                        string title = item.GetProperty("title").GetString();
                        string artist = item.GetProperty("artist").GetProperty("name").GetString();
                        string album = item.GetProperty("album").GetProperty("title").GetString();
                        string coverUrl = item.GetProperty("album").GetProperty("cover_small").GetString();

                        htmlBuilder.Append("<li style='margin-bottom:15px; display:flex; align-items:center;'>");
                        htmlBuilder.Append($"<img src='{WebUtility.HtmlEncode(coverUrl)}' alt='Album cover' style='width:50px; height:50px; margin-right:15px;' />");
                        htmlBuilder.Append($"<div><b>{WebUtility.HtmlEncode(title)}</b><br/>");
                        htmlBuilder.Append($"{WebUtility.HtmlEncode(artist)}<br/>");
                        htmlBuilder.Append($"<i>Album:</i> {WebUtility.HtmlEncode(album)}</div>");
                        htmlBuilder.Append("</li>");
                    }
                    htmlBuilder.Append("</ul></body></html>");
                    return htmlBuilder.ToString();
                }
                else
                {
                    return $"<html><body><pre>{WebUtility.HtmlEncode(json)}</pre></body></html>";
                }
            }
        }
        catch (Exception ex)
        {
            return $"<html><body><h2>Greška pri preuzimanju sa Deezer API-ja:</h2><pre>{WebUtility.HtmlEncode(ex.Message)}</pre></body></html>";
        }
    }

    private static async Task SendResponseAsync(NetworkStream stream, string content, string contentType, string status = "200 OK")
    {
        string response =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}; charset=UTF-8\r\n" +
            $"Content-Length: {Encoding.UTF8.GetByteCount(content)}\r\n" +
            "Connection: close\r\n" +
            "\r\n" +
            content;

        byte[] buffer = Encoding.UTF8.GetBytes(response);
        await stream.WriteAsync(buffer, 0, buffer.Length);
    }
}
