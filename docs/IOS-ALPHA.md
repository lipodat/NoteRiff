# Збірка iOS-альфи Noteriff

На Mac один раз встановіть повний Xcode 27.2 або 26.6, відкрийте його, прийміть ліцензію й дочекайтеся встановлення компонентів iOS. Пара Xcode 27.2 і .NET 10.0.404 потребує macOS 26.6 або новішої. Для Xcode 26.6 і .NET 10.0.302 потрібна macOS 26.2 або новіша. [Випуски .NET для iOS](https://github.com/dotnet/macios/releases)

Встановіть відповідний .NET 10 SDK і виконайте з кореня репозиторію:

```bash
dotnet workload install ios
dotnet publish src/Noteriff.iOS -c Release -r ios-arm64 \
  -p:EnableCodeSigning=false -p:CodesignRequireProvisioningProfile=false \
  -p:BuildIpa=true -p:IpaPackagePath="$PWD/src/Noteriff.iOS/bin/Noteriff-alpha.ipa"
```

Файл `src/Noteriff.iOS/bin/Noteriff-alpha.ipa` потрібно підписати для встановлення на фізичний пристрій. iOS-проєкт збирається окремо від основного рішення.

Файл передайте власнику iPhone. Він підпише й встановить його через AltServer на Windows за допомогою власного Apple Account. Перед першим запуском потрібно ввімкнути Developer Mode. [AltStore Classic для Windows](https://faq.altstore.io/altstore-classic/how-to-install-altstore-windows)

## Перша перевірка на пристрої

1. Відкрийте Noteriff офлайн у кожному з двох альбомних положень. Перевірте, що виріз не закриває кнопки та що кнопки реагують у видимих межах.
2. Натисніть «Слухати» у вбудованому рифі. Перевірте перший запуск, зупинку, повторне відтворення й плавність табів. Окремо перевірте «Слухати A–B».
3. Натисніть ▶, дозвольте мікрофон і зіграйте відкриту шосту струну. Перевірте зарахування в режимі «Чекати ноту», а потім рух і зарахування нот у режимі «У темпі».

В iOS-альфі працює класичний аналізатор. Basic Pitch, діагностичний запис і звук метронома та акомпанементу під час гри в темпі потребують окремої підтримки iOS.
