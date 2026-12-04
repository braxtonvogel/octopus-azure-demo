/-
  Paging arithmetic of the Notes App home page (DemoApp/Pages/Index.cshtml.cs, LoadPageAsync), proved for all inputs.

  C# model:
    page   is clamped to 1..1000          (MaxPage)
    size   is clamped to 1..200           (PageSize)
    skip   = (page - 1) * size            (Int32 arithmetic)
    rows   = the notes at positions skip .. skip + size, i.e. Take(size + 1) after Skip(skip)
    HasMore = rows.Count > size           (the extra row tells us an older page exists)
    shown   = the first `size` of those rows
  Positions are counted from the newest note (0) to the oldest (n - 1).
-/
namespace Paging

/-- Position of the first note on page `p` (pages start at 1). -/
def skip (p s : Nat) : Nat := (p - 1) * s

/-- Note position `i` is shown on page `p`. -/
def onPage (p s i : Nat) : Prop := skip p s ≤ i ∧ i < skip p s + s

/-- Two different pages never show the same note. -/
theorem pages_are_disjoint (s p q i : Nat) (hpq : p < q) (hp : 1 ≤ p) :
    onPage p s i → ¬ onPage q s i := by
  unfold onPage skip
  rintro ⟨_, h2⟩ ⟨h3, _⟩
  have step : p - 1 + 1 ≤ q - 1 := by omega
  have key : (p - 1) * s + s ≤ (q - 1) * s := by
    have := Nat.mul_le_mul_right s step
    rwa [Nat.add_mul, Nat.one_mul] at this
  omega

/-- Every note position is shown on some page, namely page `i / s + 1`. -/
theorem every_note_has_a_page (s i : Nat) (hs : 0 < s) : onPage (i / s + 1) s i := by
  unfold onPage skip
  rw [Nat.add_sub_cancel]
  constructor
  · exact Nat.div_mul_le_self i s
  · exact Nat.lt_div_mul_add hs

/-- A note is shown on exactly one page. -/
theorem page_is_unique (s p i : Nat) (hs : 0 < s) (hp : 1 ≤ p) (h : onPage p s i) :
    p = i / s + 1 := by
  by_cases heq : p = i / s + 1
  · exact heq
  exfalso
  rcases Nat.lt_or_gt_of_ne heq with hlt | hgt
  · exact pages_are_disjoint s p (i / s + 1) i hlt hp h (every_note_has_a_page s i hs)
  · exact pages_are_disjoint s (i / s + 1) p i hgt (Nat.le_add_left 1 _) (every_note_has_a_page s i hs) h

/-- How many rows the query returns for `n` notes: `Take(size + 1)` after `Skip(skip)`. -/
def fetched (n p s : Nat) : Nat := min (s + 1) (n - skip p s)

/-- The page offers "Older" exactly when a note exists after this page. -/
theorem has_more_iff (n p s : Nat) : s < fetched n p s ↔ skip p s + s < n := by
  unfold fetched
  omega

/-- A page never shows more than `size` notes (the extra row is dropped). -/
theorem shown_at_most_size (n p s : Nat) : min s (fetched n p s) ≤ s := Nat.min_le_left _ _

/-- With the clamps (page ≤ 1000, size ≤ 200) the offset and the row count fit in Int32. -/
theorem fits_in_int32 (p s : Nat) (hp : p ≤ 1000) (hs : s ≤ 200) :
    skip p s + s + 1 < 2 ^ 31 := by
  unfold skip
  have : (p - 1) * s ≤ 999 * 200 := Nat.mul_le_mul (by omega) hs
  have h31 : (2 : Nat) ^ 31 = 2147483648 := rfl
  omega

end Paging

#print axioms Paging.pages_are_disjoint
#print axioms Paging.every_note_has_a_page
#print axioms Paging.page_is_unique
#print axioms Paging.has_more_iff
#print axioms Paging.shown_at_most_size
#print axioms Paging.fits_in_int32
