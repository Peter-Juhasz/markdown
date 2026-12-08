using PeterJuhasz.Text.Markdown.Model;
using PeterJuhasz.Text.Markdown.Parsing;

namespace PeterJuhasz.Text.Markdown.Tests;

[TestClass]
public class ImageTests : TranslationTestBase
{
	[TestMethod]

	// basic
	[TranslationDataRow("![a](b)", """<p><img src="b" alt="a" /></p>""")]
	[TranslationDataRow("![logo](https://example.org/logo.png)", """<p><img src="https://example.org/logo.png" alt="logo" /></p>""")]
	[TranslationDataRow("this is ![a](b) image", """<p>this is <img src="b" alt="a" /> image</p>""")]
	[TranslationDataRow("![a](b) and ![c](d)", """<p><img src="b" alt="a" /> and <img src="d" alt="c" /></p>""")]
	[TranslationDataRow("![a](b) and [c](d)", """<p><img src="b" alt="a" /> and <a href="d">c</a></p>""")]

	// the mark may follow any text or node
	[TranslationDataRow("x![a](b)", """<p>x<img src="b" alt="a" /></p>""")]
	[TranslationDataRow("!![a](b)", """<p>!<img src="b" alt="a" /></p>""")]
	[TranslationDataRow("**x**![a](b)", """<p><b>x</b><img src="b" alt="a" /></p>""")]

	// empty
	[TranslationDataRow("![](b)", """<p><img src="b" alt="" /></p>""")]

	// the alternative text is not parsed as inline content
	[TranslationDataRow("![*a* `b` @user](c)", """<p><img src="c" alt="*a* `b` @user" /></p>""")]
	[TranslationDataRow("![https://example.org](b)", """<p><img src="b" alt="https://example.org" /></p>""")]

	// encoding
	[TranslationDataRow("![<a> & b](c)", """<p><img src="c" alt="&lt;a&gt; &amp; b" /></p>""")]

	// escaped
	[TranslationDataRow(@"![a\]b](c)", """<p><img src="c" alt="a]b" /></p>""")]
	[TranslationDataRow(@"\![a](b)", """<p>!<a href="b">a</a></p>""")]
	[TranslationDataRow(@"!\[a](b)", "<p>![a](b)</p>")]

	// not an image
	[TranslationDataRow("! [a](b)", """<p>! <a href="b">a</a></p>""")]
	[TranslationDataRow("![a]", "<p>![a]</p>")]
	[TranslationDataRow("![a] (b)", "<p>![a] (b)</p>")]
	[TranslationDataRow("![a](b", "<p>![a](b</p>")]
	[TranslationDataRow("!", "<p>!</p>")]

	// nested in other blocks
	[TranslationDataRow("# ![a](b)", """<h1><img src="b" alt="a" /></h1>""")]
	[TranslationDataRow("- ![a](b)", """<ul><li><img src="b" alt="a" /></li></ul>""")]
	[TranslationDataRow("1. ![a](b)", """<ol><li><img src="b" alt="a" /></li></ol>""")]
	[TranslationDataRow("> ![a](b)", """<blockquote><p><img src="b" alt="a" /></p></blockquote>""")]
	[TranslationDataRow("| ![a](b) |", """<table><tr><td><img src="b" alt="a" /></td></tr></table>""")]
	[TranslationDataRow("**![a](b)**", """<p><b><img src="b" alt="a" /></b></p>""")]
	[TranslationDataRow("^^^\n![a](b)\n^^^ caption", """<figure><p><img src="b" alt="a" /></p><figcaption>caption</figcaption></figure>""")]

	// not parsed in code
	[TranslationDataRow("`![a](b)`", "<p><code>![a](b)</code></p>")]

	public void Translate(string markdown, string expectedHtml) => AssertTranslation(markdown, expectedHtml);


	[TestMethod]

	// basic
	[TranslationDataRow("""![a](b "t")""", """<p><img src="b" alt="a" title="t" /></p>""")]
	[TranslationDataRow("![a](b 't')", """<p><img src="b" alt="a" title="t" /></p>""")]

	// empty title
	[TranslationDataRow("""![a](b "")""", """<p><img src="b" alt="a" /></p>""")]

	// the title may contain the delimiters of the image
	[TranslationDataRow("""![a](b "x) y")""", """<p><img src="b" alt="a" title="x) y" /></p>""")]

	// escaped and encoded
	[TranslationDataRow("""![a](b "x \" <y>")""", """<p><img src="b" alt="a" title="x &quot; &lt;y&gt;" /></p>""")]

	public void TranslateTitle(string markdown, string expectedHtml) => AssertTranslation(markdown, expectedHtml);


	[TestMethod]

	// no title
	[DataRow("![a](b)", "a", "b", (string?)null)]
	[DataRow("![](b)", "", "b", (string?)null)]
	[DataRow("![a]()", "a", "", (string?)null)]

	// title
	[DataRow("""![a](b "t")""", "a", "b", "t")]
	[DataRow("""![a](b "two words")""", "a", "b", "two words")]
	[DataRow("""![a](b "")""", "a", "b", (string?)null)]

	// escapes are decoded
	[DataRow(@"![a\]b](c)", "a]b", "c", (string?)null)]
	[DataRow("""![a](b "x \" y")""", "a", "b", "x \" y")]

	// the alternative text is kept as it is written
	[DataRow("![*a* `b`](c)", "*a* `b`", "c", (string?)null)]

	public void Parse(string markdown, string expectedAltText, string expectedUrl, string? expectedTitle)
	{
		var image = ParseSingleImage(markdown);
		Assert.AreEqual(expectedAltText, image.AltText);
		Assert.AreEqual(expectedUrl, image.Url);
		Assert.AreEqual(expectedTitle, image.Title);
	}


	[TestMethod]
	public void ParseFollowingText()
	{
		var document = Parser.Parse("see ![a](b)!");
		var paragraph = Assert.IsInstanceOfType<ParagraphNode>(Assert.ContainsSingle(document.Blocks));
		Assert.HasCount(3, paragraph.Runs);
		Assert.AreEqual("see ", Assert.IsInstanceOfType<TextNode>(paragraph.Runs[0]).Text);
		Assert.AreEqual("b", Assert.IsInstanceOfType<ImageNode>(paragraph.Runs[1]).Url);
		Assert.AreEqual("!", Assert.IsInstanceOfType<TextNode>(paragraph.Runs[2]).Text);
	}


	[TestMethod]
	public void ParseInFigure()
	{
		var document = Parser.Parse("^^^\n![a](b)\n^^^ caption");
		var figure = Assert.IsInstanceOfType<FigureBlockNode>(Assert.ContainsSingle(document.Blocks));
		var paragraph = Assert.IsInstanceOfType<ParagraphNode>(Assert.ContainsSingle(figure.Blocks));
		var image = Assert.IsInstanceOfType<ImageNode>(Assert.ContainsSingle(paragraph.Runs));
		Assert.AreEqual("a", image.AltText);
		Assert.AreEqual("b", image.Url);
	}


	[TestMethod]
	public void Visit()
	{
		var visitor = new ImageCollector();
		visitor.VisitDocument(Parser.Parse("![a](b)\n\n- ![c](d)\n\n**![e](f)**"));
		Assert.AreSequenceEqual(["b", "d", "f"], visitor.Urls);
	}


	private static ImageNode ParseSingleImage(string markdown)
	{
		var document = Parser.Parse(markdown);
		var paragraph = Assert.IsInstanceOfType<ParagraphNode>(Assert.ContainsSingle(document.Blocks));
		return Assert.IsInstanceOfType<ImageNode>(Assert.ContainsSingle(paragraph.Runs));
	}

	private sealed class ImageCollector : DocumentObjectModelVisitor
	{
		public List<string> Urls { get; } = [];

		protected override void Visit(ImageNode node) => Urls.Add(node.Url);
	}
}
