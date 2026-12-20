namespace MoneyAppDesktop;

/// <summary>Suggested names for common categories. A category can be in any of the three languages.</summary>
public static class Translations
{
    public static (string English, string German)? Find(string name) => Words.TryGetValue(name.Trim(), out var t) ? t : null;

    private static readonly Dictionary<string, (string, string)> Words = Parse("""
        Питание=Food=Essen und Trinken
        Продукты=Groceries=Lebensmittel
        Фаст-фуд=Fast food=Fast Food
        Сладости=Sweets=Süßigkeiten
        Обед=Lunch=Mittagessen
        Ужин=Dinner=Abendessen
        Напитки=Drinks=Getränke
        Кафе=Café=Café
        Ресторан=Restaurant=Restaurant
        Алкоголь=Alcohol=Alkohol
        Рыба=Fish=Fisch
        Хлеб=Bread=Brot
        Фрукты=Fruit=Obst
        Овощи=Vegetables=Gemüse
        Витамины=Vitamins=Vitamine
        Вода=Water=Wasser
        Детское=Children=Kinder
        Образование=Education=Bildung
        Книги=Books=Bücher
        Книга=Book=Buch
        Хобби=Hobbies=Hobbys
        Одежда=Clothes=Kleidung
        Подарок=Gift=Geschenk
        Подарки=Gifts=Geschenke
        Обувь=Shoes=Schuhe
        Игрушки=Toys=Spielzeug
        Развлечения=Entertainment=Unterhaltung
        Спорт=Sports=Sport
        Транспорт=Transport=Verkehrsmittel
        Игры=Games=Spiele
        Электроника=Electronics=Elektronik
        Автомобиль=Car=Auto
        Парковка=Parking=Parken
        Платные дороги=Tolls=Maut
        Топливо=Fuel=Kraftstoff
        Страховка=Insurance=Versicherung
        Страхование=Insurance=Versicherungen
        Уход за машиной=Car care=Autopflege
        Техобслуживание=Maintenance=Wartung
        Налоги=Taxes=Steuern
        Запчасти=Spare parts=Ersatzteile
        Инструмент=Tools=Werkzeug
        Коммунальные расходы=Housing and utilities=Wohnen und Nebenkosten
        Арендная плата=Rent=Miete
        Мобильные=Mobile phones=Mobilfunk
        Интернет=Internet=Internet
        Электроэнергия=Electricity=Strom
        Коммунальные платежи=Utilities=Nebenkosten
        Гигиена=Hygiene=Hygiene
        Косметика=Cosmetics=Kosmetik
        Путешествия=Travel=Reisen
        Музей=Museum=Museum
        Сувениры=Souvenirs=Souvenirs
        Кино=Cinema=Kino
        Бассейн=Swimming pool=Schwimmbad
        Еда=Food=Essen
        Аттракцион=Rides=Fahrgeschäfte
        Зоопарк=Zoo=Zoo
        Концерт=Concert=Konzert
        Перевод=Transfer=Umbuchung
        Цифровое=Digital=Digitales
        Подписка=Subscription=Abonnement
        Музыка=Music=Musik
        Фильмы=Films=Filme
        Хозяйственное=Household=Haushalt
        Мебель=Furniture=Möbel
        Техника=Appliances=Geräte
        Химия=Cleaning products=Reinigungsmittel
        Разное=Miscellaneous=Verschiedenes
        Украшения=Decorations=Dekoration
        Доходы=Income=Einkommen
        Зарплата=Salary=Gehalt
        Дом=Home and family=Zuhause und Familie
        Прочее=Other=Sonstiges
        Цветы=Flowers=Blumen
        Метро=Underground=U-Bahn
        Автобус=Bus=Bus
        Поезд=Train=Zug
        Самолет=Plane=Flugzeug
        Абонемент=Season ticket=Zeitkarte
        Такси=Taxi=Taxi
        Услуги=Services=Dienstleistungen
        Стрижка=Haircut=Friseur
        Документы=Documents=Dokumente
        Почта=Post=Post
        Фото=Photos=Fotos
        Доставка=Delivery=Lieferung
        Медицина=Health=Gesundheit
        Лекарства=Medicine=Medikamente
        Очки=Glasses=Brille
        Телефон=Phone=Telefon
        Инвестиции=Investments=Geldanlage
        Акции=Shares=Aktien
        Вклады=Deposits=Einlagen
        Фонды=Funds=Fonds
        Возврат=Refunds=Erstattungen
        Компенсация=Compensation=Entschädigung
        Кешбек=Cashback=Cashback
        Банк=Bank=Bank
        Комиссия=Fees=Gebühren
        Супермаркет=Supermarket=Supermarkt
        Благотворительность=Charity=Spenden
        Чаевые=Tips=Trinkgeld
        Школа=School=Schule
        Работа=Work=Arbeit
        Продажа=Sales=Verkäufe
        Коррекция=Correction=Korrektur
        """);

    private static Dictionary<string, (string, string)> Parse(string text)
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split('=')).ToList();
        for (int language = 0; language < 3; language++)
            foreach (var l in lines) result.TryAdd(l[language], (l[1], l[2])); // the first line with a name counts
        return result;
    }
}
