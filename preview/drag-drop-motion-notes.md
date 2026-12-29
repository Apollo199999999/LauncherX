# طراحی پویانمایی درگ اند دراپ برای LauncherX

پیش‌نمایش تعاملی: `preview/drag-drop-motion.html`

## اصول

1. **کارتِ زیر انگشت مقدس است.** کارت گرفته‌شده باید در یک فریم به نشانگر برسد (تأخیر مؤثر حدود ۱۲ میلی‌ثانیه)؛ بقیه‌ی عناصر هستند که نرم و کشسان جواب می‌دهند.
2. **هر تغییر هدف، فنر است نه تایمر.** فنر با موقعیت و سرعت فعلی شروع می‌کند، پس قطع شدن وسط راه هیچ پرشی ندارد.
3. **موج جهت‌دار.** وقتی جای خالی جابه‌جا می‌شود، کارت‌ها از نزدیک‌ترین فاصله به سوراخ شروع می‌کنند و با تأخیر ۱۴ میلی‌ثانیه‌ای تا چهار کارت موج می‌روند.
4. **یک سیستم، یک زبان.** مکانیک نشانگر، دیگ، جای خالی و فرود همه با یک انتگرال‌گیر فنر جلو می‌روند؛ نه ترکیب Storyboard با حلقه‌ی فریم.
5. **اکسنت فقط یک بار در هر رهاسازی.** حلقه‌ی نازک اکسنت در لحظه‌ی نشستن، بس است.

## نقشه‌ی زمانی

| فاز | محرک | حرکت | زمان / فنر |
|---|---|---|---|
| فشردن | pointer-down | مقیاس ۱ ← ۰٫۹۶ | ۹۰ms |
| برداشتن | عبور از آستانه‌ی ۵px | مقیاس ۰٫۸۸ ← ۱٫۰۶۵ (ω=22, ζ=0.55)، شیب ‎−8.۲° ← ‎−2.2°، سایه بلند می‌شود | حدود ۱۸۰ms |
| حمل | حرکت نشانگر | دنبال کردن با τ=۱۲ms، شیب ‎−2.2 + v·0.012 (سقف ±۶٫۵°)، دنباله‌ی استک ۱۲ms به ازای هر عمق | پیوسته |
| جای خالی | تغییر مرز | کارت‌ها با فنر (ω=24, ζ=0.78)، موج ۱۴ms، کشیدگی حداکثر ۳٫۵٪، مغناطیس ۲۸٪ در شعاع ۱٫۳ خانه | ۲۲۰–۲۵۰ms |
| فرود | رها کردن | دیگ با فنر (ω=24, ζ=0.66) داخل اسلات می‌نشیند و اضافه‌جهش حدود ۴٪ دارد؛ کارت واقعی زیر آن ظاهر می‌شود؛ پالس مقیاس ۱٫۰۲۸ و حلقه‌ی اکسنت | ۳۳۰ms |
| جمع شدن | رها کردن روی پوشه | مسیر سهمی رو به بالا، مقیاس تا ۰٫۳۰، چرخش ۱۴°؛ پوشه لهیدگی ۱٫۱۵×۰٫۸۴۵ و برگشت فنری (۵۴۰ms)، حلقه و جرقه‌ها روی خود کارت پوشه | ۳۴۰ms + ۵۴۰ms |
| لغو | Esc یا رها کردن بیرون | دیگ با همان فنر به خانه برمی‌گردد، ζ=0.66، بدون حلقه | حدود ۳۲۰ms |

## پارامترها

| پارامتر | مقدار پیشنهادی |
|---|---|
| فنر کارت‌ها (بازچینش) | ω=24 rad/s، ζ=0.78 |
| فنر فرود دیگ | ω=24، ζ=0.66 |
| فنر مقیاس برداشتن | ω=22، ζ=0.55 |
| فنر چرخش | ω=15، ζ=0.58 |
| شیب | ‎−2.2° پایه، ‎+0.012° به ازای هر px/s، سقف ±۶٫۵° |
| دنباله‌ی استک | ۱۲ms به ازای هر عمق، سقف ۲۶px |
| موج | ۱۴ms، حداکثر ۴ کارت (۵۶ms) |
| هیسترزیس مرز | ۱۶٪ خانه |
| مغناطیس اسلات | ۰٫۲۸ در شعاع ۱٫۳ خانه؛ روی پوشه ۰٫۴۲ |
| کشیدگی در حرکت | حداکثر ۳٫۵٪ (کاهش با ثابت ۱۸ms⁻¹) |

## نگاشت به کد فعلی

* `Classes/Motion.cs`: کنار `ShiftTo` یک انتگرال‌گیر فنر (مثلاً `SpringValue`) اضافه شود و `SlotMotion.ShiftToOrder` به جای استوری‌بورد ۱۷۰ms از آن استفاده کند. `ShiftState` می‌تواند `VelocityX/Y` را نگه دارد تا قطع و وصل وسط راه پیوسته باشد.
* `MainWindow.ReorderAnimations.cs`: `SlotMotion.LiveShiftMs` و موج به `ShiftToOrder` اضافه شود؛ `pulseNeighbours` همان پالس موج است.
* `Controls/DragGhostLayer.xaml(.cs)`: `FollowTau` از ۰٫045 به ۰٫012؛ شیب با فنر چرخشی به جای میانگین نمایی؛ ناحیه‌ی جای خالی (پد خط‌چین) به جای نوار باریک؛ پوشه‌ی هدف با هاله و مقیاس ۱٫۰۳ روی دیگ؛ `PlayCollectAsync` با مسیر سهمی و `PlayLandAsync` با اضافه‌جهش و پالس روی کارت.
* `MainWindow.DragDrop.cs`: هنگام عبور نشانگر از روی کارت پوشه، پیش‌نمایش بازچینش متوقف شود (مرز پاک شود) تا جای خالی و پوشه سر نشانگر کشمکش نکنند.

## Pitfalls found in the running app (regressions to avoid)

* **Never skip a card just because its preview slot equals its layout slot.** It may still be carrying a shift from the previous preview: it must be sprung HOME (`SpringShiftTo(..., 0, 0)`) or it stays one cell away for good — the hole that never fills and the two cards stacked on one slot after hovering back and forth.
* **Grid geometry must be measured from LAYOUT positions, not visuals.** `GridSlotMap.Capture` originally counted the columns from `TransformToVisual`, which includes the preview translations; mid-drag it read a shifted row as 6 columns, so every cell→index calculation (socket, insertion boundary, folder hit) went wrong and the grid stopped reacting. Subtract the container's `CompositeTransform.TranslateX/Y` (see `LayoutPoint`).
* **A folder target is a CELL, not a live hit test.** Hit-testing while cards are springing can catch a folder that is only passing under the cursor; that dropped the preview (index −1) and swallowed the drop. `FolderAtCell` maps the pointer to the item's index in `_dragOrder`; keep a boundary fallback (`ComputeInsertIndex`) at release if the preview was released.
* **A hold that does not travel is a selection gesture.** The global mouse-up hook ends the session; without an `_liftMoved` check it committed the gap opened at the press point (the card jumped one slot right). Selection state also needs our own `_holdSelection` list: the ListView's click handler replaces the selection with the clicked card right after the hold release.
