using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Globalization;
class Program
{
    //api kljuc sa newapija
    static readonly string apiKljuc = "3bf844ffd28f4e448d269d737fb26e0e";

    static async Task Main(string[] args)
    {
        //ispis utf-8 na konzoli
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        Console.WriteLine("Dobrodošli u News API konzolu.");
        Console.WriteLine("Možete unositi više upita redom. Za izlaz pritisnite bilo koji taster osim Enter.\n");

        while (true)
        {
            Console.Write("Izaberi endpoint (everything / top-headlines): ");
            string endpoint = Console.ReadLine()?.Trim().ToLower() ?? "everything";

            string kljucnaRec = "";
            string datumOd = "";
            string zemlja = "";

            if (endpoint == "everything")
            {
                Console.Write("Unesi ključnu reč (obavezno): ");
                kljucnaRec = Console.ReadLine()?.Trim() ?? "";

                //kljucna rec je obavezna
                if (string.IsNullOrWhiteSpace(kljucnaRec))
                {
                    Console.WriteLine("Greška: Ključna reč je obavezna.");
                    continue;
                }
                //datum nije obavezan
                Console.Write("Unesi datum 'od' (format: yyyy-MM-dd) ili ostavi prazno: ");
                string datumUnos = Console.ReadLine()?.Trim() ?? "";
                if (!string.IsNullOrEmpty(datumUnos))
                {
                    if (DateTime.TryParseExact(datumUnos, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    {
                        datumOd = dt.ToString("yyyy-MM-dd");
                    }
                    else
                    {
                        Console.WriteLine("Greška: Datum nije u ispravnom formatu (yyyy-MM-dd).");
                        continue;
                    }
                }
            }
            else if (endpoint == "top-headlines")
            {
                Console.Write("Unesi kod zemlje (npr. us, rs) ili ostavi prazno: ");
                zemlja = Console.ReadLine()?.Trim().ToLower() ?? "";
            }
            else
            {
                Console.WriteLine("Nepoznat endpoint.");
                continue;
            }
            //poziva se metoda sa NewsApi
            var jsonRezultat = await DohvatiNovostiAsync(endpoint, kljucnaRec, datumOd, zemlja);

            //da li je Api vratio rez
            if (string.IsNullOrEmpty(jsonRezultat))
            {
                Console.WriteLine("Nema podataka ili greška u pozivu API-ja.");
            }
            else
            {
                //json odgovara u objektu
                var odgovor = JsonConvert.DeserializeObject<OdgovorNovosti>(jsonRezultat);

                //provera da li postoji clanci
                if (odgovor?.Clanici == null || odgovor.Clanici.Count == 0)
                {
                    Console.WriteLine("Nema pronađenih članaka.");
                }
                else
                {
                    //obrada clanaka
                    var obradjeniClanici = odgovor.Clanici
                        .Where(c => !string.IsNullOrWhiteSpace(c.Opis))
                        .Select(c =>
                        {
                            //razvajanje opisa clanaka
                            var reci = Regex.Split(c.Opis, @"\W+")
                                            .Where(w => !string.IsNullOrWhiteSpace(w))
                                            .ToList();
                            //\W - znaci jedan iil vise karaktera koji nisu slova ili brojevi
                            //Regex.Split - deli string na reci
                            //sa whereom razdvajamo prazne stringove ili stringeo koje sadrze samo razmake
                            //i pretvaramo ga u listu stringova

                            //brojaanje reci koji pocinju malim slovom
                            int malaSlova = reci.Count(w => char.IsLower(w[0]));
                            //skup jedinstvenih reci
                            //ovde smo napravili da ToLoer(); sa ovom funkcijom da kako razdvajamo reci
                            //u predthodnom koraku da ih sada prebacimo sve u mala slova
                            //da ukoliko imamo dve iste reci samo da je jedna sa velikim slovima
                            //a druga sa malim da se broji kao jedna rec
                            var jedinstveneReci = new HashSet<string>(reci.Select(w => w.ToLower()));
                            //var jedinstveneReci = new HashSet<string>(reci);
                            //ovo bi bio slucaj kada bi se dve reci koje su iste brojale kao dve posbene
                            //pravimo novi obketar
                            return new ObradjenClanak
                            {
                                Naslov = c.Naslov,
                                Opis = c.Opis,
                                BrojRecPocevsaMalimSlovom = malaSlova,
                                BrojJedinstvenihReci = jedinstveneReci.Count
                            };
                        })
                        //soritranje clanaka po broju reci
                        .OrderByDescending(c => c.BrojJedinstvenihReci)
                        .ToList();

                    Console.WriteLine($"\nUkupno članaka: {obradjeniClanici.Count}\n");

                    //prikaz rezultata u konzoli
                    foreach (var clanak in obradjeniClanici)
                    {
                        Console.WriteLine("Naslov: " + clanak.Naslov);
                        Console.WriteLine("Opis: " + clanak.Opis);
                        Console.WriteLine($"Broj reči koje počinju malim slovom: {clanak.BrojRecPocevsaMalimSlovom}");
                        Console.WriteLine($"Broj jedinstvenih reči: {clanak.BrojJedinstvenihReci}");
                        Console.WriteLine(new string('-', 50));
                    }
                }
            }
            //upis za continue ili izlaz
            Console.WriteLine("\nZa novi upit pritisnite Enter, ili bilo koji drugi taster za izlaz...");

            var key = Console.ReadKey(intercept: true);
            if (key.Key != ConsoleKey.Enter)
            {
                break;
            }

            Console.WriteLine();
        }
    }
    //pozivanje newapija i vracanje json rezultata
    static async Task<string> DohvatiNovostiAsync(string endpoint, string kljucnaRec, string datumOd, string zemlja)
    {
        using (var client = new HttpClient())
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; NewsApiClient/1.0)");

            string url = "";
            //url za everything
            if (endpoint == "everything")
            {
                url = $"https://newsapi.org/v2/everything?q={Uri.EscapeDataString(kljucnaRec)}";

                if (!string.IsNullOrEmpty(datumOd))
                    url += $"&from={Uri.EscapeDataString(datumOd)}";

                url += "&sortBy=popularity";
            }
            //utl za top-headlines
            else if (endpoint == "top-headlines")
            {
                var parametri = new List<string>();
                if (!string.IsNullOrEmpty(zemlja))
                    parametri.Add($"country={Uri.EscapeDataString(zemlja)}");

                if (!string.IsNullOrEmpty(kljucnaRec))
                    parametri.Add($"q={Uri.EscapeDataString(kljucnaRec)}");

                string paramString = string.Join("&", parametri);
                url = $"https://newsapi.org/v2/top-headlines?{paramString}";
            }

            //dodavanje api kljuca za url
            url += $"&apiKey={apiKljuc}";

            Console.WriteLine($"Poziv URL: {url}");

            try
            {
                var response = await client.GetAsync(url);
                //provera http status kod
                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"Greška prilikom poziva News API-ja: {response.StatusCode} - {response.ReasonPhrase}");
                    return null;
                }

                //vraca sadrzaj kao string
                return await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Greška pri pozivu API-ja: {ex.Message}");
                return null;
            }
        }
    }
}
//klasa koja pravi json odgovor u newsapi
public class OdgovorNovosti
{
    [JsonProperty("articles")]
    public List<Clanak> Clanici { get; set; }
}
//klasa koja predstavlja clana
public class Clanak
{
    [JsonProperty("title")]
    public string Naslov { get; set; }

    [JsonProperty("description")]
    public string Opis { get; set; }
}
//klasa za broj odradjenih clanaka
public class ObradjenClanak
{
    public string Naslov { get; set; }
    public string Opis { get; set; }
    public int BrojRecPocevsaMalimSlovom { get; set; }
    public int BrojJedinstvenihReci { get; set; }
}
