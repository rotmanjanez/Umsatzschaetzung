# Kalkulation

Die Kalkulation beantwortet eine Frage: Welchen Umsatz hätte der Betrieb mit dem, was er eingekauft hat, machen müssen? Sie rechnet dafür vom Einkauf zum Verkauf, Ware für Ware.

## Der Rechenweg

1. **Einkauf** Die zugeordneten Rechnungspositionen des Zeitraums, umgerechnet in die Einheit des Produkts: 116 Fässer zu 50 l sind 5.800 l Fassbier. Mit [Bestand](https://docs.umsatzschaetzung.amtstools.de/latest/pruefung/#bestand) zählt nur, was verbraucht wurde.
1. **Verkaufsfähige Menge** Davon ab geht der Abzug der gewählten Ertragsregel, etwa für Schankverlust oder Bruch.
1. **Portionen** Die verkaufsfähige Menge wird auf die Produkte des Sortiments verteilt: was so verkauft wird, wie es eingekauft ist, direkt, alles andere nach seinem Rezept.
1. **Umsatz** Portionen mal Preis, netto gerechnet. Aus diesen Portionen folgt der Rohgewinnaufschlagsatz.
1. **Geschätzter Umsatz** Was keine Portion mit Preis geworden ist (Produkte ohne Preis, nicht zugeteilte Ware, Ware in keiner Rezeptur), geht mit seinem Einsatz zuzüglich dieses Satzes in den Umsatz ein.

Jede Änderung an Rechnungen, Zuordnung, Sortiment, Rezepten oder Ertragsregeln rechnet die Kalkulation sofort neu.

Der Reiter hat fünf Seiten: **Portionen**, **Ertragsregeln**, **Einkäufe**, **Übrige Einkäufe** und zuletzt das **Ergebnis**.

## Sortiment

Das Sortiment sind die Produkte, die der Betrieb führt, mit Bruttopreis und Steuersatz, wie sie auf der Karte stehen. Die Produkte und ihre Rezepte kommen aus den [Regeln](https://docs.umsatzschaetzung.amtstools.de/latest/regeln/#produkte), nur der Preis gehört zur Prüfung. Auch ein Produkt ohne Rezept kann im Sortiment stehen, etwa eine Flasche Limonade, die so verkauft wird, wie sie eingekauft ist. Ein Rezept lässt sich zusätzlich für die Prüfung anpassen, siehe [Rezeptur anpassen](#rezeptur); das Produkt steht dann mit **Rezept angepasst** in der Liste.

Nur Produkte im Sortiment bekommen Portionen. Führt das Gasthaus kein Bier 0,3 l, fließt das ganze Fassbier in die 0,5 l. Ein Produkt ohne Preis bekommt Portionen, aber keinen Umsatz; es steht mit **Preis fehlt** in der Liste, bis der Preis nachgetragen ist.

Die Speisekarte lässt sich auch als Tabelle übernehmen, siehe [Sortiment importieren und exportieren](https://docs.umsatzschaetzung.amtstools.de/latest/import-export/#sortiment).

## Portionen

Dieselbe Ware steckt oft in mehreren Produkten: Fassbier in 0,3 l und 0,5 l, Schweinefleisch in Schnitzel und Cordon Bleu. Wie der Betrieb sie tatsächlich aufgeteilt hat, weiß niemand. Das Programm setzt dafür keine Quote, sondern rechnet die Aufteilung aus, die den Einkauf am vollständigsten aufbraucht, also am wenigsten Ware übrig lässt. Die Verkaufspreise spielen dabei keine Rolle.

Unter **Portionen** steht je Produkt, wie viele Portionen es bekommen hat und welcher Umsatz daraus folgt. Ein Klick auf ein Produkt zeigt rechts, was eine Portion im Einkauf kostet, und seine Rezeptur; für die Prüfung angepasste Produkte tragen **angepasst**.

Kann ein Teil eingekauft oder selbst gemacht sein, rechnet die Kalkulation mit beidem. Pommes etwa können tiefgekühlt eingekauft oder aus Kartoffeln geschnitten sein, sobald Pommes frites ein Rezept aus Kartoffeln haben, siehe [Produkte](https://docs.umsatzschaetzung.amtstools.de/latest/regeln/#produkte). Auch dann verteilt die Kalkulation so, dass vom ganzen Einkauf möglichst wenig übrig bleibt. Kommen die Portionen eines Produkts so aus mehr als einer Herkunft, steht rechts je **Herkunft**, wie viele Portionen woraus entstanden sind; der Bericht zeigt dasselbe unter **Portionen je Herkunft**.

Teilen sich mehrere Produkte dieselben Waren, auch über Beilagen und andere Teilrezepte, ist die genaue Aufteilung oft zu aufwendig; dann rechnet das Programm sie näherungsweise. Das kommt schon bei einer kleinen Speisekarte vor. Rechts steht dann **Näherungsweise verteilt**, im Bericht ein Hinweis.

Die Aufteilung ist eine Rechnung, keine Feststellung. Sie zeigt, was der Einkauf hergibt, nicht, was tatsächlich über die Theke ging.

## Ergebnis

Die Seite zeigt:

- **Umsätze vor und nach Betriebsprüfung**: erklärter und kalkulierter Umsatz je Steuersatz, mit Differenz, einschließlich des geschätzten Umsatzes. Der Steuersatz folgt dem Produkt, nicht der Einkaufsrechnung; geschätzter Umsatz verteilt sich wie der kalkulierte Umsatz seiner Sparte.
- **Rohgewinnaufschlag**: um wie viel der Verkaufspreis über dem Einsatz liegt, getrennt nach Sparte und nur an Portionen mit Preis ermittelt. Getränke und Speisen tragen sehr verschiedene Aufschläge und sind nur getrennt zu beurteilen. Mit [Gewerbekennzahl](https://docs.umsatzschaetzung.amtstools.de/latest/pruefung/#eckdaten) vergleicht der Bericht den Satz mit der Richtsatzsammlung.

## Ertragsregeln

Auf der Seite **Ertragsregeln** stehen die Produkte und Kategorien der Prüfung, für die es eine [Ertragsregel](https://docs.umsatzschaetzung.amtstools.de/latest/regeln/#ertragsregeln) gibt. Voreingestellt ist die Standardregel, gibt es keine, **Kein Abzug**. Hat der Betrieb etwa eine alte Schankanlage mit belegbar höherem Verlust, wird hier die passende Regel gewählt; die Wahl für ein Produkt geht der für seine Kategorie vor.

Freie Prozentsätze lassen sich in der Prüfung nicht eintragen. Jeder Abzug hat einen Namen, und der Bericht nennt ihn. Fehlt eine passende Regel, wird sie unter [Regeln](https://docs.umsatzschaetzung.amtstools.de/latest/regeln/#ertragsregeln) angelegt.

## Rezeptur anpassen

Rechts neben den Portionen steht unter **Rezeptur je Portion** das Rezept des gewählten Produkts, gekennzeichnet mit **Katalog** oder **Nur diese Prüfung**: was in eine Portion geht und welcher Bestandteil die Portionen begrenzt oder im Einkauf fehlt.

- **Im Katalog bearbeiten** öffnet das Produkt unter [Regeln](https://docs.umsatzschaetzung.amtstools.de/latest/regeln/#produkte). Die Änderung gilt für alle Prüfungen.
- **Für diese Prüfung anpassen** öffnet das Rezept in einem eigenen Fenster. Mit der ersten Änderung legt die Prüfung eine Abschrift davon an. Der Katalog bleibt unverändert.

Die Abschrift ist das ganze Rezept, nicht nur die Abweichung. Die Zeilen lassen sich im Fenster bearbeiten (Produkt, Menge, Einheit, das Plus für **Produkt hinzufügen**); abweichende Zeilen zeigen grau den Katalogwert, etwa **Katalog: 200 g**. Jedes Produkt bleibt in seiner Einheit. Jede Änderung wird gespeichert und sofort gerechnet; **Fertig** schließt das Fenster. Eine Zeile ohne Produkt oder Menge zählt nicht mit; ist keine mehr gültig, bleibt die zuletzt gespeicherte Rezeptur in Kraft. Wird das Produkt aus dem Sortiment genommen, entfällt die Anpassung mit.

Ist das Rezept angepasst, stehen im Fenster zwei weitere Schaltflächen: **Auf Katalog zurücksetzen** verwirft die Anpassung. **In den Katalog übernehmen** öffnet die Regeln mit dem angepassten Rezept; ist es dort mit **Übernehmen** bestätigt, entfällt die Anpassung, und das Produkt steht wieder auf **Katalog**.

Die Prüfung merkt sich, von welchem Stand des Katalogrezepts sie abgeschrieben hat. Ändert sich das Katalogrezept danach, wird nichts übernommen; beim Produkt steht **Katalogrezept seit der Anpassung geändert**, und die Prüferin entscheidet, ob die Anpassung bleibt oder zurückgesetzt wird.

Anders als bei den Ertragsregeln wird hier ein freier Wert in die Prüfung eingetragen. Nachprüfbar bleibt er durch den Bericht, der das Rezept so führt, wie es gerechnet ist. Ist ein Rezept für jeden Betrieb falsch, gehört die Korrektur in den Katalog; weicht nur dieser Betrieb belegbar ab, etwa mit größeren Portionen oder einem anderen Salat, in die Prüfung.

## Einkäufe

Diese Seite zeigt, welche Rechnungspositionen in die Rezepturen eingehen, je Ware zusammengefasst. Waren, die so verkauft werden, wie sie eingekauft sind, stehen ebenfalls hier. In der Zeile der Ware stehen die Zahl der Positionen, die eingekaufte Menge und der Nettobetrag.

Zu Beginn ist alles zugeklappt. Ein Klick auf eine Ware zeigt ihre Positionen, die älteste Rechnung zuerst, mit der Menge laut Rechnung und umgerechnet in die Einheit der Ware; ein weiterer Klick klappt sie wieder zu. **Alle aufklappen** und **Alle zuklappen** gelten für alle gezeigten Waren. Der Filter findet eine Ware über ihren Namen, den Text ihrer Positionen und die Rechnungsnummer. Das Symbol am Ende einer Position oder ein Doppelklick öffnet die Rechnung.

Bestand steht nicht hier, sondern unter [Prüfung](https://docs.umsatzschaetzung.amtstools.de/latest/pruefung/#bestand). Lässt sich die Menge einer Position nicht umrechnen, steht sie unter [Übrige Einkäufe](#nicht-berucksichtigt).

## Übrige Einkäufe

Diese Seite zeigt, was eingekauft wurde, aber nicht über Rezeptur und Preis in den Umsatz eingeht, in zwei Listen mit Betrag und Grund.

**Nicht Teil der Ermittlung des Aufschlagsatzes**: Der Umsatz dieser Positionen wird über den Rohgewinnaufschlagsatz ihrer Sparte geschätzt (Bericht, Anhang E), sie verändern den Satz selbst aber nicht. Entweder braucht kein Produkt des Sortiments diese Ware, oder der Zuordnung fehlt der Faktor, sodass sich die Menge nicht in Portionen umrechnen lässt. Fracht und Verpackung gehören besser auf ein Produkt ohne Sparte oder aus der Zuordnung heraus. Echte Ware steht hier meist zu Recht: Kleinigkeiten, für die sich kein eigenes Produkt im Sortiment lohnt, oder Waren, die ein Rezept nicht aufs Gramm genau abbildet. Erst ein großer Betrag verdient einen zweiten Blick; dann ist oft die Zuordnung falsch, oder im Sortiment fehlt ein Produkt. Welche Produkte die Ware verwenden, steht unter [Regeln → Produkte](https://docs.umsatzschaetzung.amtstools.de/latest/regeln/#produkte).

**Nicht in der Umsatzschätzung**: Diese Positionen fehlen im Umsatz nach BP ganz: Positionen, die unter [Zuordnung](https://docs.umsatzschaetzung.amtstools.de/latest/zuordnung/index.md) noch offen sind, und Produkte, die ohne Umsatz festgelegt sind.

Pfand und Leergut stehen nicht in der Liste. Über die Zeit gleichen sie sich aus, darum zählen sie auch nicht zu den erfassten Einkäufen. Unter der Liste steht grau, was an Pfand berechnet und an Leergut gutgeschrieben wurde.

Ein Klick auf eine Zeile öffnet rechts dieselbe Ansicht wie unter [Zuordnung](https://docs.umsatzschaetzung.amtstools.de/latest/zuordnung/index.md): die Position aus der Rechnung, ihre Zuordnung mit Vorschlägen und die Belege. Eine falsche Zuordnung lässt sich dort direkt korrigieren; die Kalkulation und die Vorschau rechnen danach neu.

Ob eine Ware Umsatz bringt, hängt am Betrieb, nicht am Katalog. Das × am Ende einer Zeile unter **Nicht Teil der Ermittlung des Aufschlagsatzes** nimmt ihr Produkt aus der Schätzung, etwa bei Reinigungsmitteln oder Müllbeuteln. Das gilt für alle Positionen dieses Produkts in dieser Prüfung, auch für später eingelesene Rechnungen; sie stehen dann unter **Nicht in der Umsatzschätzung**. Das ↺ am Ende der Zeile nimmt die Festlegung zurück.

Neben **Nicht in der Umsatzschätzung** steht ihr Anteil an allen Einkäufen. So viel vom Umsatz kann die Kalkulation gar nicht erklären; vor dem Speichern sollte er klein und begründet sein.

## Grenzen

Die Kalkulation ist so gut wie ihre Annahmen:

- Rezepte sind Durchschnittswerte. Wer großzügig einschenkt, verkauft weniger Gläser aus einem Fass. Was vor Ort festgestellt ist, gehört als [angepasstes Rezept](#rezeptur) in die Prüfung.
- Ein Preis je Produkt kennt keine Happy Hour. Aktionen und Preisänderungen im Zeitraum gehören als Mischpreis in das Sortiment.
- Was nicht als Rechnung vorliegt, fehlt im Wareneinsatz.

Das Ergebnis ist Anlass für das Gespräch mit dem Steuerpflichtigen, nicht schon die Hinzuschätzung. Seine Einwände gehören als Preis, Sortiment, Bestand, angepasstes Rezept oder gewählte Ertragsregel in die Prüfung, wo sie die Rechnung sichtbar verändern.
